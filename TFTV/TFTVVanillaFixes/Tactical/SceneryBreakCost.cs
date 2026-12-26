using Base.Core;
using Base.Entities;
using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.Levels.Destruction;
using PhoenixPoint.Tactical.Levels.Mist;
using PhoenixPoint.Tactical.Levels.Nav;
using PhoenixPoint.Tactical.View;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Diagnostic (2026-12-24): an Aspida driving through scenery ran at about 9 frames a second for 6 s, with debris and
    /// walking-map updates in the game's log. While a unit that breaks scenery moves or anything breaks, and two seconds after, this times the
    /// frame's stages (FreeAimOpeningCost's marks: physics, rendering, scripts) and the game's steps: breaking the props,
    /// throwing the debris, rebuilding the walking map, refreshing what every side sees. "[SceneryBreak] ..." for each frame
    /// of 50 ms or more, and one summary of the whole drive. To compare without our prop collision, Ctrl+Shift+F7 puts the
    /// game's own back. Remove before a public release.
    /// </summary>
    internal static class SceneryBreakCost
    {
        private const double SlowMs = 50.0;
        private const double AfterMs = 2000.0;
        private const int MaxLogsPerDrive = 25;

        private sealed class Step
        {
            public int Calls;
            public long Ticks;
        }

        private sealed class Running
        {
            public string Name;
            public long Started, Inner;
        }

        private static readonly Dictionary<MethodBase, string> Names = new Dictionary<MethodBase, string>();
        private static readonly Stack<Running> Open = new Stack<Running>();
        private static readonly Dictionary<string, Step> FrameSteps = new Dictionary<string, Step>();

        // The drive.
        private static readonly Dictionary<string, Step> DriveSteps = new Dictionary<string, Step>();
        private static long[] _driveStages;
        private static bool _active;
        private static long _lastMoved;
        private static string _who;
        private static int _frames;
        private static int _slow;
        private static double _ms;
        private static double _slowMs;
        private static double _worstMs;
        private static int _gcs;
        private static int _logs;
        private static int _touching;
        private static long _queriesAtFrameStart;
        private static int _stepsAtFrameStart;
        private static int _physicsSteps;
        private static int _worstPieces;
        private static long _queries;

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        /// <summary>A unit that breaks what it walks into has moved: the timing starts, or goes on.</summary>
        private static void Moved(TacticalDemolitionComponent demolition)
        {
            Broke(() => demolition.TacticalActor != null ? demolition.TacticalActor.DisplayName + " moving" : "a unit moving");
        }

        /// <summary>
        /// Scenery is breaking, whatever broke it: a grenade, a shot, or someone walking through a glass wall, which froze the
        /// game for a second and a half with no vehicle about (playtest 2026-12-24).
        /// </summary>
        private static void Broke(Func<string> who)
        {
            _lastMoved = Stopwatch.GetTimestamp();
            TFTVAIShotMemo.Clear();

            if (_active)
            {
                return;
            }

            FreeAimOpeningCost.Install();
            DriveSteps.Clear();
            FrameSteps.Clear();
            Open.Clear();
            _driveStages = null;
            _who = who();
            _physicsSteps = _stepsAtFrameStart = PhysicsSteps();
            _worstPieces = 0;
            _frames = _slow = _gcs = _logs = _touching = 0;
            _ms = _slowMs = _worstMs = 0;
            _queries = 0;
            _queriesAtFrameStart = PhysicsCastCost.LeafCalls;
            _active = true;
        }

        /// <summary>Called at the end of every frame once the stages are marked.</summary>
        internal static void FrameEnds(double ms, int gcs, string[] stages, long[] stageTicks)
        {
            if (!_active)
            {
                return;
            }

            long queries = Math.Max(0, PhysicsCastCost.LeafCalls - _queriesAtFrameStart);
            _queriesAtFrameStart = PhysicsCastCost.LeafCalls;
            _queries += queries;
            int stepsNow = PhysicsSteps();
            int frameSteps = stepsNow - _stepsAtFrameStart;
            _stepsAtFrameStart = stepsNow;
            _frames++;
            _ms += ms;
            _gcs += gcs;
            _worstMs = Math.Max(_worstMs, ms);

            if (_driveStages == null || _driveStages.Length != stageTicks.Length)
            {
                _driveStages = new long[stageTicks.Length];
            }

            for (int i = 0; i < stageTicks.Length; i++)
            {
                _driveStages[i] += stageTicks[i];
            }

            if (ms >= SlowMs)
            {
                _slow++;
                _slowMs += ms;

                if (_logs < MaxLogsPerDrive)
                {
                    _logs++;
                    string pieces = Pieces();
                    TFTVLogger.Always($"[SceneryBreak] {ms:0} ms frame, {_who}, {gcs} garbage collections, {queries} physics queries, {frameSteps} physics steps, {pieces}. " +
                        $"Stages: {Stages(stages, stageTicks, 1.0)}. Steps: {List(FrameSteps, 0.5)}");

                    int physics = Array.FindIndex(stages, s => s.Contains("PhysicsFixedUpdate"));

                    if (_touching < 3 && physics >= 0 && Ms(stageTicks[physics]) > 4.0 * Math.Max(1, frameSteps))
                    {
                        _touching++;
                        TFTVLogger.Always($"[SceneryBreak] {Ms(stageTicks[physics]) / Math.Max(1, frameSteps):0.0} ms a physics step; the loose pieces touch: {Touching()}");
                    }
                }
            }

            foreach (KeyValuePair<string, Step> step in FrameSteps)
            {
                Add(DriveSteps, step.Key, step.Value.Ticks, step.Value.Calls);
            }

            FrameSteps.Clear();
            Open.Clear();

            if (Ms(Stopwatch.GetTimestamp() - _lastMoved) > AfterMs)
            {
                _active = false;

                if (_slow == 0)
                {
                    return;
                }

                TFTVLogger.Always($"[SceneryBreak] over ({_who}): {_frames} frames in {_ms / 1000.0:0.0} s ({_frames * 1000.0 / Math.Max(1.0, _ms):0} fps), " +
                    $"{_slow} over {SlowMs:0} ms ({_slowMs / 1000.0:0.0} s), the slowest {_worstMs:0} ms; {_gcs} garbage collections, {_queries} physics queries, {stepsNow - _physicsSteps} physics steps, at most {_worstPieces} loose bodies moving; " +
                    $"our prop collision {(PropDrawnColliders.Enabled ? "on" : "off")}. All of it, in ms. Stages: {Stages(stages, _driveStages, 5.0)}. Steps: {List(DriveSteps, 2.0)}");
            }
        }

        /// <summary>Physics steps since the level began. More than one or two a frame: the game is catching up on slow frames.</summary>
        private static int PhysicsSteps() => UnityEngine.Mathf.RoundToInt(UnityEngine.Time.fixedTime / UnityEngine.Time.fixedDeltaTime);

        /// <summary>The loose bodies the physics is moving and their shapes. Only asked in the slow frames that are logged.</summary>
        private static string Pieces()
        {
            int moving = 0;
            int shapes = 0;

            foreach (UnityEngine.Rigidbody body in UnityEngine.Object.FindObjectsOfType<UnityEngine.Rigidbody>())
            {
                if (!body.isKinematic && !body.IsSleeping())
                {
                    moving++;
                    shapes += body.GetComponentsInChildren<UnityEngine.Collider>().Length;
                }
            }

            _worstPieces = Math.Max(_worstPieces, moving);
            return $"{moving} loose bodies moving with {shapes} shapes";
        }

        private static readonly UnityEngine.Collider[] Touched = new UnityEngine.Collider[64];

        /// <summary>What the loose pieces' boxes lie against, with the triangles of the meshes among it.</summary>
        private static string Touching()
        {
            Dictionary<string, int> found = new Dictionary<string, int>();

            foreach (UnityEngine.Rigidbody body in UnityEngine.Object.FindObjectsOfType<UnityEngine.Rigidbody>())
            {
                if (body.isKinematic || body.IsSleeping())
                {
                    continue;
                }

                foreach (UnityEngine.BoxCollider box in body.GetComponentsInChildren<UnityEngine.BoxCollider>())
                {
                    if (!box.enabled)
                    {
                        continue;
                    }

                    int count = UnityEngine.Physics.OverlapBoxNonAlloc(box.transform.TransformPoint(box.center),
                        UnityEngine.Vector3.Scale(box.size, box.transform.lossyScale) * 0.5f + UnityEngine.Vector3.one * 0.02f, Touched, box.transform.rotation,
                        ~0, UnityEngine.QueryTriggerInteraction.Ignore);

                    for (int i = 0; i < count; i++)
                    {
                        UnityEngine.Collider other = Touched[i];

                        if (other.attachedRigidbody == body || UnityEngine.Physics.GetIgnoreLayerCollision(box.gameObject.layer, other.gameObject.layer)
                            || UnityEngine.Physics.GetIgnoreCollision(box, other))
                        {
                            continue;
                        }

                        UnityEngine.MeshCollider mesh = other as UnityEngine.MeshCollider;
                        string name = other.attachedRigidbody != null && !other.attachedRigidbody.isKinematic ? "other pieces"
                            : $"{other.name} ({(mesh == null ? other.GetType().Name : mesh.sharedMesh == null ? "no mesh" : $"{(mesh.convex ? "convex" : "mesh")} {mesh.sharedMesh.GetIndexCount(0) / 3} triangles")}, layer {other.gameObject.layer})";
                        found.TryGetValue(name, out int times);
                        found[name] = times + 1;
                    }
                }
            }

            return found.Count == 0 ? "nothing" : string.Join(" | ", found.OrderByDescending(f => f.Value).Take(10).Select(f => $"{f.Key} x{f.Value}"));
        }

        private static string Stages(string[] names, long[] ticks, double from)
        {
            return string.Join(" | ", ticks.Select((t, i) => new KeyValuePair<string, double>(names[i], Ms(t)))
                .Where(s => s.Value >= from).OrderByDescending(s => s.Value).Take(12).Select(s => $"{s.Key} {s.Value:0.0}"));
        }

        private static string List(Dictionary<string, Step> steps, double from)
        {
            string text = string.Join(" | ", steps.Where(s => Ms(s.Value.Ticks) >= from).OrderByDescending(s => s.Value.Ticks).Take(20)
                .Select(s => $"{s.Key} {Ms(s.Value.Ticks):0.0} ({s.Value.Calls}x)"));
            return text.Length > 0 ? text : $"none over {from:0.#} ms";
        }

        private static void Add(Dictionary<string, Step> steps, string name, long ticks, int calls)
        {
            if (!steps.TryGetValue(name, out Step step))
            {
                steps[name] = step = new Step();
            }

            step.Calls += calls;
            step.Ticks += ticks;
        }

        [HarmonyPatch]
        internal static class Steps_SceneryBreak_Patch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach ((Type type, string name) in new[]
                {
                    (typeof(TacticalDemolitionComponent), "ActorMoved"),
                    (typeof(Breakable), "ApplyDamage"),
                    (typeof(Breakable), "Explode"),
                    (typeof(Destructable), "ApplyDamage"),
                    (typeof(Destructable), "RemoveDoomedTiles"),
                    (typeof(DebrisChunks), "Tick"),
                    (typeof(DebrisChunks), "Explode"),
                    (typeof(DebrisChunks), "TryFractureAndDestroy"),
                    (typeof(DebrisChunks), "UpdateLifes"),
                    (typeof(DebrisChunks), "UpdateHulks"),
                    (typeof(TacticalNavLinkCreator), "UpdateNavLinks"),
                    (typeof(TacticalVoxelMatrix), "UpdateVoxelMatrix"),
                    (typeof(TacticalFactionVision), "OnMapUpdated"),
                    (typeof(TacticalFactionVision), "OnActorMoved"),
                    (typeof(TacticalLevelController), "ActorMoved"),
                    (typeof(ActorComponent), "SetTransform"),
                    (typeof(TacticalView), "Update"),
                    // Every coroutine of the game, the AI's turn among them; what the other names here take is not in it.
                    (typeof(TimingScheduler), "Update"),
                })
                {
                    foreach (MethodInfo method in AccessTools.GetDeclaredMethods(type).Where(m => m.Name == name && !m.IsAbstract))
                    {
                        Names[method] = $"{type.Name}.{name}";
                        yield return method;
                    }
                }

                // Coroutines: their work is in the compiler's own classes.
                foreach ((Type type, string name) in new[]
                {
                    // After an update it tells everyone: what each side sees, the move ranges.
                    (typeof(TacticalMap), "HandleMapUpdateRequests"),
                    (typeof(Destructable), "BreakCRT"),
                })
                {
                    MethodInfo step = type.GetNestedTypes(AccessTools.all).Where(t => t.Name.StartsWith("<" + name + ">d__"))
                        .Select(t => AccessTools.Method(t, "MoveNext")).FirstOrDefault(m => m != null);

                    if (step != null)
                    {
                        Names[step] = $"{type.Name}.{name}";
                        yield return step;
                    }
                }
            }

            [HarmonyPriority(Priority.First)]
            private static void Prefix(MethodBase __originalMethod, object __instance, out object __state)
            {
                __state = null;

                if (__instance is TacticalDemolitionComponent demolition)
                {
                    try
                    {
                        Moved(demolition);
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }

                else if (__originalMethod.Name == "Explode" || __originalMethod.Name == "RemoveDoomedTiles")
                {
                    try
                    {
                        Broke(() => $"{(__instance as UnityEngine.Object)?.name ?? "scenery"} breaking");
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }

                if (_active && Names.TryGetValue(__originalMethod, out string name))
                {
                    __state = Start(name);
                }
            }

            [HarmonyPriority(Priority.Last)]
            private static void Postfix(object __state)
            {
                Stop(__state as Running);
            }
        }

        /// <summary>
        /// Which coroutine: after a glass wall broke, one frame spent 76 ms in coroutines none of the other names covered
        /// (playtest 2026-12-24).
        /// </summary>
        [HarmonyPatch]
        internal static class EachCoroutine_SceneryBreak_Patch
        {
            private static readonly Dictionary<Type, string> NameOf = new Dictionary<Type, string>();
            private static readonly FieldInfo Coroutine = AccessTools.Field(AccessTools.Inner(typeof(TimingScheduler), "Updateable"), "Coroutine");

            private static MethodBase TargetMethod() => AccessTools.Method(typeof(TimingScheduler), "CallUpdateable");

            private static void Prefix(object __1, out object __state)
            {
                __state = null;

                if (!_active)
                {
                    return;
                }

                object coroutine = Coroutine?.GetValue(__1);

                if (coroutine == null)
                {
                    return;
                }

                Type type = coroutine.GetType();

                if (!NameOf.TryGetValue(type, out string name))
                {
                    NameOf[type] = name = $"{type.DeclaringType?.Name}.{type.Name}";
                }

                __state = Start(name);
            }

            private static void Postfix(object __state)
            {
                Stop(__state as Running);
            }
        }

        /// <summary>
        /// The walking map's rebuild. These coroutines have a fault block, which Harmony can't rewrite (the hook class failed at
        /// start-up, 2026-12-24), so the coroutine they return is wrapped instead, and only while the timing runs.
        /// </summary>
        [HarmonyPatch]
        internal static class Coroutines_SceneryBreak_Patch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(TacticalMap), "UpdateMapCoroutine");
                yield return AccessTools.Method(typeof(TacTileGraphBuilderParallel), "Build");
                yield return AccessTools.Method(typeof(TacTileGraphBuilderParallel), "BuildTiles");
                yield return AccessTools.Method(typeof(TacTileGraphBuilderParallel), "FilterTileSupport");
                yield return AccessTools.Method(typeof(TacTileGraphBuilderParallel), "BuildAdjacency");
            }

            private static void Postfix(MethodBase __originalMethod, ref IEnumerator<NextUpdate> __result)
            {
                if (_active && __result != null)
                {
                    __result = new Timed(__result, $"{__originalMethod.DeclaringType?.Name}.{__originalMethod.Name}");
                }
            }
        }

        /// <summary>A coroutine that does what the one inside does, with each of its steps timed.</summary>
        private sealed class Timed : IEnumerator<NextUpdate>
        {
            private readonly IEnumerator<NextUpdate> _inner;
            private readonly string _name;

            internal Timed(IEnumerator<NextUpdate> inner, string name)
            {
                _inner = inner;
                _name = name;
            }

            public NextUpdate Current => _inner.Current;

            object IEnumerator.Current => _inner.Current;

            public bool MoveNext()
            {
                Running step = _active ? Start(_name) : null;

                try
                {
                    return _inner.MoveNext();
                }
                finally
                {
                    Stop(step);
                }
            }

            public void Reset() => _inner.Reset();

            public void Dispose() => _inner.Dispose();
        }

        private static Running Start(string name)
        {
            Running step = new Running { Name = name, Started = Stopwatch.GetTimestamp() };
            Open.Push(step);
            return step;
        }

        private static void Stop(Running step)
        {
            if (step == null || !Open.Contains(step))
            {
                return;
            }

            long ticks = Stopwatch.GetTimestamp() - step.Started;

            // Anything above it threw and never stopped.
            while (Open.Pop() != step)
            {
            }

            Add(FrameSteps, step.Name, ticks - step.Inner, 1);

            if (Open.Count > 0)
            {
                Open.Peek().Inner += ticks;
            }
        }
    }
}
