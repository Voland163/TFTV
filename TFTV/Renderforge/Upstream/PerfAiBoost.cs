// Renderforge 1.7.1.0 (9c8802f 2026-12-28) (c) 2026 Morgott, https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge
// CC BY-NC 4.0, see Renderforge/LICENSE. Changed for TFTV: namespace. Imported by script; don't edit here.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Base;
using Base.AI;
using Base.AI.Defs;
using Base.Collections;
using Base.Core;
using Base.Entities;
using Base.Entities.Statuses;
using Base.Levels;
using Base.Levels.Nav;
using Base.Levels.Nav.Tiled;
using Base.Utils;
using Base.Utils.Maths;
using HarmonyLib;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.Entities.Characters;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Considerations;
using PhoenixPoint.Tactical.AI.TargetGenerators;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.Levels.Destruction;
using PhoenixPoint.Tactical.Levels.Mist;
using PhoenixPoint.Tactical.View;
using UnityEngine;

namespace TFTV.Renderforge
{
    /// <summary>100%-deterministic AI-turn and combat-spike accelerators (gated on PerfFixes.BitAiBoost):
    /// 1. TacticalFactionVision.CheckVisibleLine + public 7-arg CheckVisibleLineBetweenActors: conservative range cull before cover/TargetDummy IK.
    /// 2. TiledNav.CalculatePath (Dst.IsNaN() flood): root-to-leaf memoized backtrace + GraphNode.RemoveLinkTarget zero-boxing loop.
    /// 3. AIFaction.EvaluateTargets: MonoMod-safe outer Prefix pre-resolving considerations &amp; curves via AnimationCurve.length (zero Keyframe[] allocs).
    /// 4. AIActorMovementZoneTargetGenerator.FillTargets: hoist stable DiscardEverySecondPosition sort + lazy zero-alloc HasCoversAround outside runsCount loop.
    /// 5. AISafePathConsideration.Evaluate + IsVisibleAlongPath: skip already-seeing enemies + same-frame enemy list reuse (no per-tile ToList).
    /// 6. DestructableBase.GetCollidersBounds + SupportStruct.Tick: reused List&lt;Collider&gt;, OverlapBoxNonAlloc, per-Tick bounds cache invalidated on destroy.</summary>
    internal static class PerfAiBoost
    {
        // ---------------------------------------------------------------------
        // Stats (verified live via PerfStatus)
        // ---------------------------------------------------------------------
        private static int _visionLineCulled;
        private static int _visionActorCulled;
        private static int _floodMemoRuns;
        private static int _floodMemoHits;
        private static int _removeLinkHits;
        private static int _evalTargetsRuns;
        private static int _evalCurvesSaved;
        private static int _moveZoneRuns;
        private static int _moveZoneCoverHits;
        private static int _safePathRuns;
        private static int _safePathEnemySkipped;
        private static int _supportTicks;
        private static int _supportBoundsHits;
        private static int _colliderBoundsHits;

        // Batch 1 (BitAiTurbo) stats
        private static int _vis8AimFast;
        private static int _vis8DummySnap;
        private static int _safePosRuns;
        private static int _shootScoresRuns;
        private static int _disabledFilterHits;
        private static int _disabledFilterRebuilds;
        private static int _moveAsyncRuns;
        private static int _coverHits;
        private static int _coverMisses;
        private static int _coverInvalidations;
        private static int _owFastSkip;
        private static int _npAStarRuns;
        private static long _aiThinkMs;
        private static long _aiPrecalcWaitMs;
        private static long _aiTurnMs;
        private static long _aiEvalPrecalcMs;
        private static int _activeAiTurnDepth;

        internal static void Reset()
        {
            // #2 TiledNav flood memo scratch is [ThreadStatic] and always cleared in finally; never mutate cross-thread.

            // #3 AIFaction.EvaluateTargets scratch (keep compiled delegates bound so live coroutines never NRE).
            _evalScratchTable = new ConditionalWeakTable<AIFaction, EvalScratch>();

            // #4 AIActorMovementZoneTargetGenerator pooled lists
            _moveTargetPool.Clear();

            // #5 AISafePathConsideration reusable enemy scratch
            _safePathEnemiesScratch.Clear();

            // #6 DestructableBase + SupportStruct scratch & cache
            _colliderScratch.Clear();
            _inCollidersBounds = false;
            Array.Clear(_supportOverlapBuf, 0, _supportOverlapBuf.Length);
            _supportTransformSet.Clear();
            _supportActorsScratch.Clear();
            _supportNonDbColliders.Clear();
            _supportNodeCache.Clear();
            _inSupportTick = false;

            // Batch 1 (BitAiTurbo) caches, scratch & telemetry
            _aimPointListPool.Clear();
            _shootTargetScratchPool.Clear();
            _disabledFilterCache = new ConditionalWeakTable<AIAbilityDisabledStateConsiderationDef, DisabledFilterCacheEntry>();
            OnCoverMapLifecycle();
            Array.Clear(_coverClipsBuf, 0, _coverClipsBuf.Length);
            _activeOverwatches.Clear();
            _overwatchSynced = false;
            Interlocked.Exchange(ref _aiThinkMs, 0L);
            Interlocked.Exchange(ref _aiPrecalcWaitMs, 0L);
            Interlocked.Exchange(ref _aiTurnMs, 0L);
            Interlocked.Exchange(ref _aiEvalPrecalcMs, 0L);
        }

        internal static void AppendStats(StringBuilder sb)
        {
            long thinkMs = Interlocked.Read(ref _aiThinkMs);
            long precalcMs = Interlocked.Read(ref _aiPrecalcWaitMs);
            long turnMs = Interlocked.Read(ref _aiTurnMs);
            // aiTime=think/precalc/other/turn (other includes TimeYield waits, execution, animations & settling).
            long otherMs = turnMs - thinkMs - precalcMs;
            if (otherMs < 0L)
                otherMs = 0L;

            sb.Append(" visCull=").Append(_visionLineCulled).Append('/').Append(_visionActorCulled)
              .Append(" flood=").Append(_floodMemoRuns).Append('/').Append(_floodMemoHits)
              .Append(" rmLink=").Append(_removeLinkHits)
              .Append(" aiEval=").Append(_evalTargetsRuns).Append('/').Append(_evalCurvesSaved)
              .Append(" mvZone=").Append(_moveZoneRuns).Append('/').Append(_moveZoneCoverHits)
              .Append(" safePath=").Append(_safePathRuns).Append('/').Append(_safePathEnemySkipped)
              .Append(" sup=").Append(_supportTicks).Append('/').Append(_supportBoundsHits).Append('/').Append(_colliderBoundsHits)
              .Append(" vis8=").Append(_vis8AimFast).Append('/').Append(_vis8DummySnap)
              .Append(" safePos=").Append(_safePosRuns)
              .Append(" shootSc=").Append(_shootScoresRuns)
              .Append(" disFilt=").Append(_disabledFilterHits).Append('/').Append(_disabledFilterRebuilds)
              .Append(" mvAsync=").Append(_moveAsyncRuns)
              .Append(" cov=").Append(_coverHits).Append('/').Append(_coverMisses).Append('/').Append(_coverInvalidations)
              .Append(" owSkip=").Append(_owFastSkip)
              .Append(" npAStar=").Append(_npAStarRuns)
              .Append(" aiTime=").Append(thinkMs).Append('/').Append(precalcMs).Append('/').Append(otherMs).Append('/').Append(turnMs);
        }

        private static AccessTools.FieldRef<TObj, TField> CreateFieldRef<TObj, TField>(string fieldName)
        {
            FieldInfo fi = AccessTools.Field(typeof(TObj), fieldName);
            if (fi == null)
                return null;
            try { return AccessTools.FieldRefAccess<TObj, TField>(fi); }
            catch (Exception) { return null; }
        }

        private static AccessTools.FieldRef<TField> CreateStaticFieldRef<TField>(Type type, string fieldName)
        {
            FieldInfo fi = AccessTools.Field(type, fieldName);
            if (fi == null)
                return null;
            try { return AccessTools.StaticFieldRefAccess<TField>(fi); }
            catch (Exception) { return null; }
        }

        // =====================================================================
        // #1 TacticalFactionVision.CheckVisibleLine + private 8-arg CheckVisibleLineBetweenActors
        // =====================================================================
        private const float VisionCullEps = 0.05f;
        private static readonly List<List<Vector3>> _aimPointListPool = new List<List<Vector3>>(4);
        private static readonly AccessTools.FieldRef<CharacterTargetDummy, Dictionary<IDamageReceiver, DamageTracker>> _dummyTrackersRef =
            CreateFieldRef<CharacterTargetDummy, Dictionary<IDamageReceiver, DamageTracker>>("_trackers");

        private static List<Vector3> RentAimPointList()
        {
            int last = _aimPointListPool.Count - 1;
            if (last >= 0)
            {
                List<Vector3> list = _aimPointListPool[last];
                _aimPointListPool.RemoveAt(last);
                return list;
            }
            return new List<Vector3>(16);
        }

        private static void ReturnAimPointList(List<Vector3> list)
        {
            list.Clear();
            if (_aimPointListPool.Count < 4)
                _aimPointListPool.Add(list);
        }

        internal static bool CheckVisibleLinePrefix(
            TacticalActorBase fromActor,
            Vector3 fromActorPos,
            Vector3 dst,
            float basePerceptionRange,
            float rangeMultiplier,
            bool peek,
            ref bool __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiBoost))
                return true;
            // Only cull when peek + covers would actually run cover OverlapBox queries;
            // non-peek / non-cover actors already go straight to CastVisibilityLineCheck.
            if (!peek || fromActor == null)
                return true;
            TacticalPerception tp = fromActor.TacticalPerceptionBase as TacticalPerception;
            if (tp == null || !tp.UsesCovers)
                return true;

            float baseRange = basePerceptionRange;
            if (fromActor.IsFromViewerFaction)
            {
                baseRange = Mathf.Max(baseRange, TacticalNavigationComponent.ExtendRangeWithNavAgentRadius(1.45f, fromActor));
            }
            float effectiveRange = (fromActor is TacticalActor ta)
                ? ta.CharacterStats.GetPerception()
                : tp.TacticalPerceptionBaseDef.PerceptionRange;
            effectiveRange *= rangeMultiplier;
            effectiveRange = Mathf.Max(effectiveRange, baseRange);
            if (float.IsNaN(effectiveRange) || float.IsInfinity(effectiveRange))
                return true;

            Vector3 visionPointAt = tp.GetVisionPointAt(fromActorPos);
            float distSq = (dst - visionPointAt).sqrMagnitude;
            if (float.IsNaN(distSq))
                return true;

            if (effectiveRange < 0f)
            {
                __result = false;
                _visionLineCulled++;
                return false;
            }

            // Every CastVisibilityLineCheck origin is visionPointAt +/- u * VisionPeekDistance (|u| <= 1).
            float maxReach = effectiveRange + Mathf.Abs(tp.TacticalPerceptionDef.VisionPeekDistance) + VisionCullEps;
            if (distSq > maxReach * maxReach)
            {
                __result = false;
                _visionLineCulled++;
                return false;
            }
            return true;
        }

        internal static bool CheckVisibleLineBetweenActors8Prefix(
            TacticalActorBase fromActor,
            Vector3 fromActorPos,
            TacticalActorBase toActor,
            bool checkAllPoints,
            float basePerceptionRange,
            Vector3? otherPos,
            float rangeMultiplier,
            PhysicsCast visibilityCast,
            ref bool __result)
        {
            bool boostOn = PerfFixes.IsOn(PerfFixes.BitAiBoost);
            bool turboOn = PerfFixes.IsOn(PerfFixes.BitAiTurbo);
            if (!boostOn && !turboOn)
                return true;
            if (fromActor == null || toActor == null)
                return true;
            if (fromActor == toActor)
            {
                if (turboOn)
                {
                    __result = true;
                    return false;
                }
                return true;
            }
            // Let vanilla emit its exact Debug.LogError if either actor is not in play.
            if (!fromActor.InPlay || !toActor.InPlay)
                return true;

            TacticalPerceptionBase fromPercep = fromActor.TacticalPerceptionBase;
            TacticalPerceptionBase toPercep = toActor.TacticalPerceptionBase;
            if (fromPercep == null || toPercep == null || toActor.TacticalLevel == null || toActor.TacticalLevel.LightsManager == null)
                return true;

            Vector3 dst = otherPos.HasValue ? toPercep.GetVisionPointAt(otherPos.Value) : toActor.VisionPoint;
            float nightVision = TacticalFactionVision.GetNightVisionValue(fromActor);
            float mult = rangeMultiplier * TacticalFactionVision.GetSizeAndStealthVisibilityMultiplier(toActor);
            mult *= Mathf.Max(toActor.TacticalLevel.LightsManager.GetIlluminationFactorFor(toActor), nightVision);

            // Exact CalculateMinPerceptionRange(toActor, basePerceptionRange).
            float minRange = float.IsInfinity(basePerceptionRange)
                ? basePerceptionRange
                : (toActor.IsCloaked ? 0f : basePerceptionRange);

            float baseRange = minRange;
            if (fromActor.IsFromViewerFaction)
            {
                baseRange = Mathf.Max(baseRange, TacticalNavigationComponent.ExtendRangeWithNavAgentRadius(1.45f, fromActor));
            }
            float effectiveRange = (fromActor is TacticalActor fromTa)
                ? fromTa.CharacterStats.GetPerception()
                : fromPercep.TacticalPerceptionBaseDef.PerceptionRange;
            effectiveRange *= mult;
            effectiveRange = Mathf.Max(effectiveRange, baseRange);

            if (!float.IsNaN(effectiveRange) && !float.IsInfinity(effectiveRange))
            {
                Vector3 visionPointAt = fromPercep.GetVisionPointAt(fromActorPos);
                float distSq = (dst - visionPointAt).sqrMagnitude;
                if (!float.IsNaN(distSq))
                {
                    if (effectiveRange < 0f)
                    {
                        __result = false;
                        _visionActorCulled++;
                        return false;
                    }

                    TacticalPerception fromTp = fromPercep as TacticalPerception;
                    float peekDist = (fromTp != null && fromTp.UsesCovers)
                        ? Mathf.Abs(fromTp.TacticalPerceptionDef.VisionPeekDistance)
                        : 0f;

                    float aimMargin = 0f;
                    if (checkAllPoints && toActor is TacticalActor)
                    {
                        // Generous conservative sphere around target vision point covering all idle/pose aim points (human..Scylla).
                        Capsule cap = toPercep.GetCapsuleLocal();
                        float toHeight = Mathf.Max(Mathf.Max(cap.p0.y, cap.p1.y) + cap.r, toPercep.VisionHeight);
                        NavMeshNavigationComponent nav = toPercep.Navigation;
                        float navRadius = (nav != null && nav.AgentNavSettings.AgentRadius > cap.r)
                            ? nav.AgentNavSettings.AgentRadius
                            : cap.r;
                        aimMargin = toHeight + navRadius * 2f + 2.5f;
                    }

                    float maxReach = effectiveRange + peekDist + aimMargin + VisionCullEps;
                    if (distSq > maxReach * maxReach)
                    {
                        __result = false;
                        _visionActorCulled++;
                        return false;
                    }
                }
            }

            if (!turboOn)
                return true;

            bool coverScope = EnterSyncCoverScope(fromActor.Map);
            try
            {
                if (TacticalFactionVision.CheckVisibleLine(fromActor, fromActorPos, dst, minRange, mult, true, visibilityCast))
                {
                    __result = true;
                    return false;
                }

                TacticalActor tacticalActor = toActor as TacticalActor;
                if (!checkAllPoints || tacticalActor == null)
                {
                    __result = false;
                    return false;
                }

                // Snapshot aim point positions into a reentrant pooled List<Vector3> (zero LINQ / ToList allocs;
                // preserves TacticalActor.GetAimPoints() & MP2 TacticalObjectiveSync.MissionAimPoints null filter;
                // TargetDummy positions are ALWAYS snapshotted before Deactivate(), never raycast during active dummy).
                List<Vector3> aimPoints = RentAimPointList();
                try
                {
                    if (!otherPos.HasValue)
                    {
                        IEnumerable<Transform> points = tacticalActor.GetAimPoints();
                        if (points != null)
                        {
                            foreach (Transform ap in points)
                            {
                                if (ap != null)
                                    aimPoints.Add(ap.position);
                            }
                        }
                        _vis8AimFast++;
                    }
                    else
                    {
                        CharacterTargetDummy dummy = tacticalActor.TargetDummy;
                        dummy.PlaceForIdle(otherPos.Value, false, false);
                        try
                        {
                            if (_dummyTrackersRef != null)
                            {
                                Dictionary<IDamageReceiver, DamageTracker> trackers = _dummyTrackersRef(dummy);
                                foreach (KeyValuePair<IDamageReceiver, DamageTracker> kv in trackers)
                                {
                                    Transform ap = kv.Value.GetAimPoint();
                                    if (ap != null)
                                        aimPoints.Add(ap.position);
                                }
                            }
                            else
                            {
                                foreach (Transform ap in dummy.GetAimPoints())
                                {
                                    if (ap != null)
                                        aimPoints.Add(ap.position);
                                }
                            }
                        }
                        finally
                        {
                            dummy.Deactivate();
                        }
                        _vis8DummySnap++;
                    }

                    int count = aimPoints.Count;
                    for (int i = 0; i < count; i++)
                    {
                        if (TacticalFactionVision.CheckVisibleLine(fromActor, fromActorPos, aimPoints[i], minRange, mult, true, visibilityCast))
                        {
                            __result = true;
                            return false;
                        }
                    }

                    __result = false;
                    return false;
                }
                finally
                {
                    ReturnAimPointList(aimPoints);
                }
            }
            finally
            {
                if (coverScope)
                    ExitSyncCoverScope();
            }
        }

        // =====================================================================
        // #2 TiledNav.CalculatePath (Dijkstra flood memo) + GraphNode.RemoveLinkTarget
        // =====================================================================
        private struct FloodMemo
        {
            public float Dist;
            public int Steps;
            public bool Valid;
        }

        private static bool _tiledNavInitDone;
        private static bool _tiledNavReady;
        private static Func<TiledNav, NodePathSourceData, NodePath> _tiledNavGetNodePath;
        private static readonly Pathfinder<GraphNode>.FloodConditionCallback _floodCondDelegate = FloodCondCallback;
        // [ThreadStatic] because MoveAbility runs TiledNav.CalculatePath on background Task.Factory.StartNew threads.
        [ThreadStatic] private static Dictionary<GraphNode, FloodMemo> _floodMemo;
        [ThreadStatic] private static List<GraphNode> _floodWalkScratch;
        [ThreadStatic] private static float _floodMaxLenSq;
        [ThreadStatic] private static bool _inFloodMemo;

        internal static bool InitTiledNavBridge()
        {
            if (_tiledNavInitDone)
                return _tiledNavReady;
            _tiledNavInitDone = true;

            MethodInfo miGetNodePath = AccessTools.Method(typeof(TiledNav), "GetNodePath", new[] { typeof(NodePathSourceData) });
            if (miGetNodePath != null)
            {
                try
                {
                    _tiledNavGetNodePath = (Func<TiledNav, NodePathSourceData, NodePath>)Delegate.CreateDelegate(
                        typeof(Func<TiledNav, NodePathSourceData, NodePath>), miGetNodePath);
                }
                catch (Exception)
                {
                    _tiledNavGetNodePath = null;
                }
            }
            _tiledNavReady = _tiledNavGetNodePath != null;
            return _tiledNavReady;
        }

        private static bool FloodCondCallback(GraphNode origin, GraphNode current, float distanceToStart)
        {
            return (origin.Center.SetY(0f) - current.Center.SetY(0f)).sqrMagnitude <= _floodMaxLenSq;
        }

        internal static bool TiledNavCalculatePathPrefix(TiledNav __instance, NavMeshPathRequest request)
        {
            // Only accelerate Dst.IsNaN() Dijkstra flood branch; leave A* / single-goal paths vanilla.
            if (!PerfFixes.IsOn(PerfFixes.BitAiBoost) || _inFloodMemo || request == null || !request.Dst.IsNaN() || _tiledNavGetNodePath == null)
                return true;
            if (__instance.IsUpdatingNavMesh())
                return true;

            NodeGraphBuilder nodeBuilder = __instance.GetNodeBuilder(request.NavAreas);
            if (nodeBuilder == null)
                return true;

            NodeGraph nodeGraph = nodeBuilder.NodeGraph;
            NodeAreas areas = new NodeAreas(request.NavAreas.GetBitMask());
            TiledNavObstacle tiledNavObstacle = request.Obstacle as TiledNavObstacle;
            NodeObstacle obstacleToIgnore = tiledNavObstacle != null ? tiledNavObstacle.NodeObstacle : null;
            float maxDistance = request.MaxPathLength * request.NavCostFactorFuncs.MaxCostFactorFunc(request.NavAreas);
            NodePathSourceData sourceData = new NodePathSourceData();
            sourceData.Set(nodeGraph, request.Src, areas, obstacleToIgnore, maxDistance, request.NavCostFactorFuncs);

            NodePath nodePath = _tiledNavGetNodePath(__instance, sourceData);
            request.Status = PathStatus.Invalid;
            if (nodePath == null)
            {
                request.SetContents(null);
                return false;
            }

            Dictionary<GraphNode, FloodMemo> floodMemo = _floodMemo;
            if (floodMemo == null)
            {
                floodMemo = new Dictionary<GraphNode, FloodMemo>(2048);
                _floodMemo = floodMemo;
            }
            List<GraphNode> walkScratch = _floodWalkScratch;
            if (walkScratch == null)
            {
                walkScratch = new List<GraphNode>(128);
                _floodWalkScratch = walkScratch;
            }

            _inFloodMemo = true;
            float prevMaxLenSq = _floodMaxLenSq;
            int localMemoHits = 0;
            try
            {
                _floodMaxLenSq = request.MaxPathLength * request.MaxPathLength;
                nodePath.FloodWhileConditionIsMet(_floodCondDelegate);

                List<FloodedPoint> floodedPoints = request.FloodedPoints;
                floodedPoints.Clear();

                Dictionary<GraphNode, Pathfinder<GraphNode>.NodeInfo> visited = nodePath.GetVisitedNodeInfos_Dijkstra();
                if (floodedPoints.Capacity < visited.Count)
                    floodedPoints.Capacity = visited.Count;

                GraphNode origin = nodePath.SourceData.Origin;
                NodeAreas srcAreas = nodePath.SourceData.Areas;
                NodeObstacle srcObstacle = nodePath.SourceData.ObstacleToIgnore;

                floodMemo.Clear();
                floodMemo[origin] = new FloodMemo { Dist = 0f, Steps = 1, Valid = true };
                Interlocked.Increment(ref _floodMemoRuns);

                foreach (KeyValuePair<GraphNode, Pathfinder<GraphNode>.NodeInfo> kv in visited)
                {
                    GraphNode key = kv.Key;
                    if (floodMemo.TryGetValue(key, out FloodMemo existing))
                    {
                        localMemoHits++;
                        if (existing.Valid)
                        {
                            floodedPoints.Add(new FloodedPoint
                            {
                                Point = key.Center,
                                DistanceToStart = existing.Dist
                            });
                        }
                        continue;
                    }

                    walkScratch.Clear();
                    Pathfinder<GraphNode>.NodeInfo cur = kv.Value;
                    float baseDist = 0f;
                    int baseSteps = 0;
                    bool valid = false;
                    bool cycleOverflow = false;

                    while (true)
                    {
                        GraphNode node = cur.Node;
                        if (floodMemo.TryGetValue(node, out FloodMemo ancestor))
                        {
                            localMemoHits++;
                            if (ancestor.Valid)
                            {
                                if (walkScratch.Count + ancestor.Steps > 4096)
                                {
                                    cycleOverflow = true;
                                }
                                else
                                {
                                    baseDist = ancestor.Dist;
                                    baseSteps = ancestor.Steps;
                                    valid = true;
                                    walkScratch.Add(node);
                                }
                            }
                            break;
                        }

                        walkScratch.Add(node);
                        if (walkScratch.Count > 4096)
                        {
                            cycleOverflow = true;
                            break;
                        }

                        if (node.Equals(origin))
                        {
                            baseDist = 0f;
                            baseSteps = 1;
                            valid = true;
                            break;
                        }

                        cur = cur.CameFromNodeInfo;
                        if (cur == null)
                        {
                            valid = false;
                            break;
                        }
                    }

                    if (cycleOverflow)
                    {
                        // Delegate to vanilla BacktracePath so it throws the exact vanilla diagnostic InvalidOperationException.
                        List<Pathfinder<GraphNode>.PathElement> errPath = new List<Pathfinder<GraphNode>.PathElement>(64);
                        nodePath.BacktracePath(key, errPath, true);
                        continue;
                    }

                    int walkCount = walkScratch.Count;
                    if (!valid)
                    {
                        for (int k = 0; k < walkCount; k++)
                        {
                            floodMemo[walkScratch[k]] = new FloodMemo { Dist = 0f, Steps = 0, Valid = false };
                        }
                        continue;
                    }

                    // Sum left-to-right from origin/memoized ancestor to leaf using exact GetDistance (NOT NodeInfo.DistanceToStart).
                    float dist = baseDist;
                    int steps = baseSteps;
                    for (int k = walkCount - 2; k >= 0; k--)
                    {
                        GraphNode prev = walkScratch[k + 1];
                        GraphNode curr = walkScratch[k];
                        float edgeDist = prev.GetDistance(curr, srcAreas, GraphNode.AreasType.Effective, srcObstacle);
                        dist = dist + edgeDist;
                        steps++;
                        floodMemo[curr] = new FloodMemo { Dist = dist, Steps = steps, Valid = true };
                    }

                    floodedPoints.Add(new FloodedPoint
                    {
                        Point = key.Center,
                        DistanceToStart = dist
                    });
                }

                // ReleaseNodePath(nodePath) — placed after loop to match vanilla (not called if cycle check throws).
                nodePath.RefCount--;
                return false;
            }
            finally
            {
                if (localMemoHits > 0)
                    Interlocked.Add(ref _floodMemoHits, localMemoHits);
                _floodMaxLenSq = prevMaxLenSq;
                floodMemo.Clear();
                walkScratch.Clear();
                _inFloodMemo = false;
            }
        }

        internal static bool GraphNodeRemoveLinkTargetPrefix(GraphNode __instance, NodeLink link, GraphNode node)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiBoost))
                return true;

            List<GraphNode.LinkTarget> links = __instance.Links;
            int count = links.Count;
            for (int i = 0; i < count; i++)
            {
                GraphNode.LinkTarget lt = links[i];
                if (ReferenceEquals(lt.Link, link) && ReferenceEquals(lt.Node, node))
                {
                    links.RemoveAt(i);
                    break;
                }
            }
            _removeLinkHits++;
            return false;
        }

        // =====================================================================
        // #3 AIFaction.EvaluateTargets (MonoMod-safe outer Prefix, zero MoveNext transpile)
        // =====================================================================
        private sealed class EvalScratch
        {
            public AIConsideration[] Considerations = new AIConsideration[8];
            public AnimationCurve[] Curves = new AnimationCurve[8];

            public void EnsureCapacity(int count)
            {
                if (Considerations.Length < count)
                {
                    Considerations = new AIConsideration[count];
                    Curves = new AnimationCurve[count];
                }
            }

            public void ClearUsed(int count)
            {
                if (count > 0)
                {
                    Array.Clear(Considerations, 0, count);
                    Array.Clear(Curves, 0, count);
                }
            }
        }

        private static bool _aiEvalInitDone;
        private static bool _aiEvalReady;
        private static AccessTools.FieldRef<AIFaction, LazyCache<AITargetGeneratorDef, AITargetGenerator>> _aiTargetGenCacheRef;
        private static AccessTools.FieldRef<AIFaction, LazyCache<AIConsiderationDef, AIConsideration>> _aiConsCacheRef;
        private static AccessTools.FieldRef<AIFaction, LazyCache<AIConsiderationCombinerDef, AIConsiderationCombiner>> _aiCombinerCacheRef;
        private static AccessTools.FieldRef<AIFaction, LazyCache<AIScoredTarget>> _aiScoredCacheRef;
        private static AccessTools.FieldRef<AIFaction, List<AIScoredTarget>> _aiCurEvalTargetsRef;
        private static AccessTools.FieldRef<AIFaction, List<AIScoredTarget>> _aiCurEvalScoredRef;
        private static AnimationCurve _aiDefaultCurve;
        private static MethodInfo _miGetActionScore;
        private static MethodInfo _miFilterTargets;
        private static Func<AIFaction, AIAction, IAIActor, object, float> _aiGetActionScore;
        private static Func<AIFaction, IList<AIScoredTarget>, float, float, float, int, List<AIScoredTarget>> _aiFilterTargets;
        private static ConditionalWeakTable<AIFaction, EvalScratch> _evalScratchTable = new ConditionalWeakTable<AIFaction, EvalScratch>();
        private static readonly ConditionalWeakTable<AIFaction, EvalScratch>.CreateValueCallback _createEvalScratch = CreateEvalScratch;

        private static EvalScratch CreateEvalScratch(AIFaction key) => new EvalScratch();

        internal static bool InitAiEvalBridge()
        {
            if (_aiEvalInitDone)
                return _aiEvalReady;
            _aiEvalInitDone = true;

            _aiTargetGenCacheRef = CreateFieldRef<AIFaction, LazyCache<AITargetGeneratorDef, AITargetGenerator>>("_targetGeneratorsCache");
            _aiConsCacheRef = CreateFieldRef<AIFaction, LazyCache<AIConsiderationDef, AIConsideration>>("_considerationsCache");
            _aiCombinerCacheRef = CreateFieldRef<AIFaction, LazyCache<AIConsiderationCombinerDef, AIConsiderationCombiner>>("_considerationCombinersCache");
            _aiScoredCacheRef = CreateFieldRef<AIFaction, LazyCache<AIScoredTarget>>("_scoredTargetsCache");
            _aiCurEvalTargetsRef = CreateFieldRef<AIFaction, List<AIScoredTarget>>("_currentEvalTargets");
            _aiCurEvalScoredRef = CreateFieldRef<AIFaction, List<AIScoredTarget>>("_currentEvalScoredTargets");
            _aiDefaultCurve = AccessTools.Field(typeof(AIFaction), "DefaultConsiderationCurve")?.GetValue(null) as AnimationCurve;
            _miGetActionScore = AccessTools.Method(typeof(AIFaction), "GetActionScore", new[] { typeof(AIAction), typeof(IAIActor), typeof(object) });
            _miFilterTargets = AccessTools.Method(typeof(AIFaction), "FilterTargets", new[] { typeof(IList<AIScoredTarget>), typeof(float), typeof(float), typeof(float), typeof(int) });

            _aiEvalReady = _aiTargetGenCacheRef != null
                && _aiConsCacheRef != null
                && _aiCombinerCacheRef != null
                && _aiScoredCacheRef != null
                && _aiCurEvalTargetsRef != null
                && _aiCurEvalScoredRef != null
                && _aiDefaultCurve != null
                && _miGetActionScore != null
                && _miFilterTargets != null;
            return _aiEvalReady;
        }

        private static bool EnsureAiEvalDelegates()
        {
            // Bound lazily after startup so Harmony detours (e.g. TFTV AIMovesPatches.FilterTargetsPatch) are in place.
            if (_aiGetActionScore == null && _miGetActionScore != null)
            {
                try
                {
                    _aiGetActionScore = (Func<AIFaction, AIAction, IAIActor, object, float>)Delegate.CreateDelegate(
                        typeof(Func<AIFaction, AIAction, IAIActor, object, float>), _miGetActionScore);
                }
                catch (Exception)
                {
                    _aiGetActionScore = null;
                }
            }
            if (_aiFilterTargets == null && _miFilterTargets != null)
            {
                try
                {
                    _aiFilterTargets = (Func<AIFaction, IList<AIScoredTarget>, float, float, float, int, List<AIScoredTarget>>)Delegate.CreateDelegate(
                        typeof(Func<AIFaction, IList<AIScoredTarget>, float, float, float, int, List<AIScoredTarget>>), _miFilterTargets);
                }
                catch (Exception)
                {
                    _aiFilterTargets = null;
                }
            }
            return _aiGetActionScore != null && _aiFilterTargets != null;
        }

        internal static bool AiFactionEvaluateTargetsPrefix(
            AIFaction __instance,
            AIAction action,
            IAIActor actor,
            object context,
            IList<AIScoredTarget> actionTargets,
            AIFaction.TargetEvaluatedHandler onTargetEvaluated,
            ref IEnumerator<NextUpdate> __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiBoost) || !_aiEvalReady || !EnsureAiEvalDelegates())
                return true;

            Func<AIFaction, AIAction, IAIActor, object, float> getActionScore = _aiGetActionScore;
            Func<AIFaction, IList<AIScoredTarget>, float, float, float, int, List<AIScoredTarget>> filterTargets = _aiFilterTargets;
            if (getActionScore == null || filterTargets == null)
                return true;

            _evalTargetsRuns++;
            __result = FastEvaluateTargets(__instance, action, actor, context, actionTargets, onTargetEvaluated, getActionScore, filterTargets);
            return false;
        }

        private static IEnumerator<NextUpdate> FastEvaluateTargets(
            AIFaction faction,
            AIAction action,
            IAIActor actor,
            object context,
            IList<AIScoredTarget> actionTargets,
            AIFaction.TargetEvaluatedHandler onTargetEvaluated,
            Func<AIFaction, AIAction, IAIActor, object, float> getActionScore,
            Func<AIFaction, IList<AIScoredTarget>, float, float, float, int, List<AIScoredTarget>> filterTargets)
        {
            float actionScore = getActionScore(faction, action, actor, context);
            if (actionScore < 0.0001f)
            {
                yield break;
            }

            LazyCache<AITargetGeneratorDef, AITargetGenerator> targetGenCache = _aiTargetGenCacheRef(faction);
            LazyCache<AIConsiderationDef, AIConsideration> consCache = _aiConsCacheRef(faction);
            LazyCache<AIConsiderationCombinerDef, AIConsiderationCombiner> combinerCache = _aiCombinerCacheRef(faction);
            LazyCache<AIScoredTarget> scoredCache = _aiScoredCacheRef(faction);
            List<AIScoredTarget> curTargets = _aiCurEvalTargetsRef(faction);
            List<AIScoredTarget> curScored = _aiCurEvalScoredRef(faction);
            AnimationCurve defaultCurve = _aiDefaultCurve;
            EvalScratch scratch = _evalScratchTable.GetValue(faction, _createEvalScratch);

            curScored.Clear();
            AITargetGenerator prevGenerator = null;
            AITargetEvaluation[] evaluations = action.ActionDef.Evaluations;
            int evalCount = evaluations.Length;
            int resolvedCount = 0;

            try
            {
                for (int ei = 0; ei < evalCount; ei++)
                {
                    AITargetEvaluation eval = evaluations[ei];
                    if (faction.TimeOff)
                    {
                        yield return faction.TimeYield();
                        faction.TimeRestart();
                    }

                    curTargets.Clear();
                    AITargetGenerator targetGenerator = targetGenCache.Get(eval.TargetGeneratorDef);
                    yield return TimingScheduler.CurrentScheduler.CurrentUpdateable.Timing.Call(
                        targetGenerator.FillTargets(faction, actor, context, prevGenerator, curScored, curTargets));

                    if (faction.TimeOff)
                    {
                        yield return faction.TimeYield();
                        faction.TimeRestart();
                    }

                    if (curTargets.Count == 0 && eval.FallbackTargetGeneratorDef != null)
                    {
                        targetGenerator = targetGenCache.Get(eval.FallbackTargetGeneratorDef);
                        yield return TimingScheduler.CurrentScheduler.CurrentUpdateable.Timing.Call(
                            targetGenerator.FillTargets(faction, actor, context, prevGenerator, curScored, curTargets));
                    }

                    if (faction.TimeOff)
                    {
                        yield return faction.TimeYield();
                        faction.TimeRestart();
                    }

                    prevGenerator = targetGenerator;
                    curScored.Clear();
                    AIConsiderationCombiner consCombiner = combinerCache.Get(action.ActionDef.ConsiderationCombinerDef);
                    AIAdjustedConsideration[] considerations = eval.Considerations;
                    int consCount = considerations.Length;

                    scratch.EnsureCapacity(consCount);
                    resolvedCount = consCount;
                    AIConsideration[] consArr = scratch.Considerations;
                    AnimationCurve[] curveArr = scratch.Curves;

                    for (int ci = 0; ci < consCount; ci++)
                    {
                        AIConsideration cons = consCache.Get(considerations[ci].Consideration);
                        consArr[ci] = cons;
                        cons.OnBeforeEvaluation(actor, curTargets);
                    }

                    // Resolve curves once per eval via zero-alloc AnimationCurve.length (< 2 uses DefaultConsiderationCurve).
                    for (int ci = 0; ci < consCount; ci++)
                    {
                        AnimationCurve curve = considerations[ci].ScoreCurve;
                        curveArr[ci] = (curve.length < 2) ? defaultCurve : curve;
                    }

                    int targetCount = curTargets.Count;
                    for (int ti = 0; ti < targetCount; ti++)
                    {
                        if (faction.TimeOff)
                        {
                            yield return faction.TimeYield();
                            faction.TimeRestart();
                        }

                        AIScoredTarget evalTarget = curTargets[ti];
                        IAITarget target = evalTarget.Target;
                        consCombiner.Reset();

                        for (int ci = 0; ci < consCount; ci++)
                        {
                            float rawScore = consArr[ci].Evaluate(actor, target, context);
                            if (float.IsNaN(rawScore) || rawScore < 0f || rawScore > 1f)
                            {
                                throw new InvalidOperationException(
                                    "Consideration " + considerations[ci].Consideration + " returned out of range score " + rawScore + " for actor " + actor + " target " + target);
                            }
                            float score = curveArr[ci].Evaluate(rawScore);
                            _evalCurvesSaved++;
                            consCombiner.AddScore(score);
                            if (consCombiner.CanEarlyExit())
                            {
                                break;
                            }
                        }

                        float combinedScore = consCombiner.GetCombinedScore();
                        if (onTargetEvaluated != null)
                            onTargetEvaluated(target, combinedScore);

                        if (combinedScore >= 0.0001f)
                        {
                            AIScoredTarget scored = scoredCache.New();
                            scored.Actor = actor;
                            scored.Action = action;
                            scored.Target = target;
                            scored.Score = evalTarget.Score * combinedScore;
                            curScored.Add(scored);
                        }

                        if (faction.TimeOff)
                        {
                            yield return faction.TimeYield();
                            faction.TimeRestart();
                        }
                    }

                    for (int ci = 0; ci < consCount; ci++)
                    {
                        consArr[ci].OnAfterEvaluation(actor, curTargets);
                    }

                    scratch.ClearUsed(resolvedCount);
                    resolvedCount = 0;

                    List<AIScoredTarget> filtered = filterTargets(
                        faction, curScored, eval.TopScoresToConsiderPerc, eval.MinNumberOfTargetsPerc, eval.MaxNumberOfTargetsPerc, eval.MinNumberOfTargets);
                    if (filtered != null)
                    {
                        curScored.Clear();
                        curScored.AddRange(filtered);
                    }
                }
            }
            finally
            {
                if (resolvedCount > 0)
                    scratch.ClearUsed(resolvedCount);
            }

            int finalCount = curScored.Count;
            for (int i = 0; i < finalCount; i++)
            {
                AIScoredTarget st = curScored[i];
                st.Score *= actionScore;
                actionTargets.Add(st);
            }
        }

        // =====================================================================
        // #4 AIActorMovementZoneTargetGenerator.FillTargets
        // =====================================================================
        private struct IndexedMoveTarget
        {
            public MoveAbilityTargetData Data;
            public int OrigIndex;
            public byte CoverState; // 0 = unknown, 1 = no cover, 2 = has cover
        }

        private sealed class IndexedMoveTargetComparer : IComparer<IndexedMoveTarget>
        {
            public int Compare(IndexedMoveTarget a, IndexedMoveTarget b)
            {
                int cmp = a.Data.Position.x.CompareTo(b.Data.Position.x);
                if (cmp != 0)
                    return cmp;
                cmp = a.Data.Position.z.CompareTo(b.Data.Position.z);
                if (cmp != 0)
                    return cmp;
                return a.OrigIndex.CompareTo(b.OrigIndex);
            }
        }

        private static readonly IndexedMoveTargetComparer _moveTargetComparer = new IndexedMoveTargetComparer();
        private static readonly List<List<IndexedMoveTarget>> _moveTargetPool = new List<List<IndexedMoveTarget>>(4);
        private static readonly AccessTools.FieldRef<AIActorMovementZoneTargetGenerator, IgnoredAbilityDisabledStatesFilter> _moveGenFilterRef =
            CreateFieldRef<AIActorMovementZoneTargetGenerator, IgnoredAbilityDisabledStatesFilter>("_ignoredDisabledStatesFilter");

        private static List<IndexedMoveTarget> RentMoveTargetList()
        {
            int last = _moveTargetPool.Count - 1;
            if (last >= 0)
            {
                List<IndexedMoveTarget> list = _moveTargetPool[last];
                _moveTargetPool.RemoveAt(last);
                return list;
            }
            return new List<IndexedMoveTarget>(256);
        }

        private static void ReturnMoveTargetList(List<IndexedMoveTarget> list)
        {
            list.Clear();
            if (_moveTargetPool.Count < 4)
                _moveTargetPool.Add(list);
        }

        private static bool FastHasCoversAround(TacticalActor actor, Vector3 pos)
        {
            TacticalMap map = actor.Map;
            float height = actor.TacticalPerception.Height;
            List<Vector3> dirs = TacticalMap.OrthogonalGridDirections;
            int dirCount = dirs.Count;
            for (int i = 0; i < dirCount; i++)
            {
                if (map.GetCoverInfoInDirection(pos, dirs[i], height).CoverType != CoverType.None)
                    return true;
            }
            return false;
        }

        private static float GetMinNormalizedZoneRange(TacticalActor actor)
        {
            float maxFrac = -1f;
            foreach (Equipment equipment in actor.Equipments.Equipments)
            {
                if (equipment.FractApToUse > maxFrac)
                    maxFrac = equipment.FractApToUse;
            }
            return 1f - maxFrac;
        }

        internal static bool MoveZoneFillTargetsPrefix(
            AIActorMovementZoneTargetGenerator __instance,
            AIFaction faction,
            IAIActor actor,
            object context,
            AITargetGenerator prevGen,
            IList<AIScoredTarget> prevGenTargets,
            IList<AIScoredTarget> targets,
            ref IEnumerator<NextUpdate> __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiBoost) || _moveGenFilterRef == null)
                return true;

            _moveZoneRuns++;
            __result = FastMoveZoneFillTargets(__instance, faction, actor, prevGen, prevGenTargets, targets);
            return false;
        }

        private static IEnumerator<NextUpdate> FastMoveZoneFillTargets(
            AIActorMovementZoneTargetGenerator gen,
            AIFaction faction,
            IAIActor actor,
            AITargetGenerator prevGen,
            IList<AIScoredTarget> prevGenTargets,
            IList<AIScoredTarget> targets)
        {
            AIActorMovementZoneTargetGeneratorDef def = gen.Def;
            TacticalActor tacActor = (TacticalActor)actor;
            IMoveAbility moveAbility;
            if (def.MoveAbilityDef != null)
            {
                TacticalAbility abilityWithDef = tacActor.GetAbilityWithDef<TacticalAbility>(def.MoveAbilityDef);
                if (abilityWithDef == null)
                    throw new InvalidOperationException(tacActor.name + " doesn't have " + def.MoveAbilityDef.name);
                moveAbility = abilityWithDef as IMoveAbility;
                if (moveAbility == null)
                    throw new InvalidOperationException(def.MoveAbilityDef.name + " is not an IMoveAbility");
            }
            else
            {
                moveAbility = tacActor.GetAbility<MoveAbility>();
            }

            if (!moveAbility.IsEnabled(_moveGenFilterRef(gen)))
                yield break;

            int runsCount = (prevGen == null) ? 1 : prevGenTargets.Count;
            IEnumerable<MoveAbilityTargetData> targetsData = null;
            if (prevGen != null)
            {
                float minWeaponCost = tacActor.MaxActionPoints;
                bool hasWeapon = false;
                for (int i = 0; i < runsCount; i++)
                {
                    AIScoredTarget scored = prevGenTargets[i];
                    if (scored != null && scored.Target != null)
                    {
                        TacAITarget tacPrev = scored.Target as TacAITarget;
                        Weapon weapon = tacPrev != null ? tacPrev.Equipment as Weapon : null;
                        if (weapon != null)
                        {
                            hasWeapon = true;
                            float predCost = weapon.DefaultShootAbility.PredictionActionPointCost;
                            if (predCost < minWeaponCost)
                                minWeaponCost = predCost;
                        }
                    }
                }
                if (!hasWeapon)
                {
                    targetsData = moveAbility.GetTargetsData();
                }
                else
                {
                    float remainingMove = tacActor.MaxMoveRange - minWeaponCost;
                    if (!(remainingMove >= 0f))
                        yield break;
                    float pathBudget = remainingMove - ((TacticalAbility)moveAbility).PredictionActionPointCost;
                    if (pathBudget >= 0f)
                    {
                        TacticalPathRequest aiPathRequest = tacActor.TacticalLevel.GetAiPathRequest(tacActor, pathBudget);
                        targetsData = moveAbility.GetTargetsData(aiPathRequest);
                    }
                }
            }
            else
            {
                targetsData = moveAbility.GetTargetsData();
            }

            float normalizedZoneRange = moveAbility.GetNormalizedZoneRange(def.ZoneRange);
            float maxMoveAndActRange = (!def.PositionsWithCoverOnly || !Utl.LesserThan(normalizedZoneRange, 1f, 0.01f))
                ? (moveAbility.MaxActionPointCost * normalizedZoneRange)
                : (moveAbility.MaxActionPointCost * GetMinNormalizedZoneRange(tacActor));

            if (runsCount <= 0)
                yield break;

            List<IndexedMoveTarget> materialized = RentMoveTargetList();
            try
            {
                if (targetsData != null)
                {
                    List<MoveAbilityTargetData> tdList = targetsData as List<MoveAbilityTargetData>;
                    if (tdList != null)
                    {
                        int tdCount = tdList.Count;
                        if (materialized.Capacity < tdCount)
                            materialized.Capacity = tdCount;
                        for (int k = 0; k < tdCount; k++)
                        {
                            materialized.Add(new IndexedMoveTarget { Data = tdList[k], OrigIndex = k, CoverState = 0 });
                        }
                    }
                    else
                    {
                        int idx = 0;
                        foreach (MoveAbilityTargetData td in targetsData)
                        {
                            materialized.Add(new IndexedMoveTarget { Data = td, OrigIndex = idx++, CoverState = 0 });
                        }
                    }
                }

                // Hoist DiscardEverySecondPosition sort ONCE outside runsCount (stable via OrigIndex tie-break -> identical to LINQ OrderBy/ThenBy).
                if (def.DiscardEverySecondPosition && materialized.Count > 0)
                {
                    if (materialized.Count > 1)
                        materialized.Sort(_moveTargetComparer);

                    // Keep only even indices (0, 2, 4, ...) in-place, matching vanilla count % 2 != 0 skip.
                    int writeIdx = 0;
                    int total = materialized.Count;
                    for (int k = 0; k < total; k += 2)
                    {
                        materialized[writeIdx++] = materialized[k];
                    }
                    if (writeIdx < total)
                        materialized.RemoveRange(writeIdx, total - writeIdx);
                }

                float moveAbilityCost = ((TacticalAbility)moveAbility).PredictionActionPointCost;
                bool hasMinDistance = def.MinValidMovementDistance > 0f;
                bool usePathDist = def.UsePathDistance;
                float minValidDist = def.MinValidMovementDistance;
                bool coverOnly = def.PositionsWithCoverOnly;
                bool includeSelf = def.IncludeSelfActorPosition;
                byte selfCoverState = 0; // 0 = unknown, 1 = no cover, 2 = has cover

                int matCount = materialized.Count;
                for (int i2 = 0; i2 < runsCount; i2++)
                {
                    AIScoredTarget prevScoredTarget = (prevGen != null) ? prevGenTargets[i2] : null;
                    if (prevScoredTarget != null && prevScoredTarget.Target != null)
                    {
                        Weapon weapon2 = ((TacAITarget)prevScoredTarget.Target).Equipment as Weapon;
                        if (weapon2 != null)
                        {
                            maxMoveAndActRange = tacActor.GetMaxMoveAndActRange(
                                weapon2.DefaultShootAbility, moveAbility, IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsAndEquipmentNotSelected);
                        }
                    }

                    Vector3 actorPos = tacActor.Pos;
                    for (int ti = 0; ti < matCount; ti++)
                    {
                        if (faction.TimeOff)
                        {
                            yield return faction.TimeYield();
                            faction.TimeRestart();
                            actorPos = tacActor.Pos;
                        }

                        IndexedMoveTarget entry = materialized[ti];
                        MoveAbilityTargetData target = entry.Data;
                        float effLen = moveAbilityCost > 0f ? moveAbilityCost : target.PathLength;
                        if (Utl.GreaterThan(effLen, maxMoveAndActRange, 0.01f))
                            continue;

                        if (hasMinDistance)
                        {
                            bool tooClose = usePathDist
                                ? Utl.GreaterThan(minValidDist, effLen)
                                : Utl.GreaterThan(minValidDist, (target.Position - actorPos).magnitude);
                            if (tooClose)
                                continue;
                        }

                        if (coverOnly)
                        {
                            byte cs = entry.CoverState;
                            if (cs == 0)
                            {
                                cs = FastHasCoversAround(tacActor, target.Position) ? (byte)2 : (byte)1;
                                entry.CoverState = cs;
                                materialized[ti] = entry;
                            }
                            else
                            {
                                _moveZoneCoverHits++;
                            }
                            if (cs != 2)
                                continue;
                        }

                        TacAITarget tacAITarget = new TacAITarget
                        {
                            Pos = target.Position,
                            PathLength = target.PathLength,
                            MoveAbility = moveAbility
                        };
                        AIScoredTarget item;
                        if (prevScoredTarget != null)
                        {
                            tacAITarget.MergeWith(prevScoredTarget.Target);
                            item = new AIScoredTarget
                            {
                                Target = tacAITarget,
                                Score = prevScoredTarget.Score
                            };
                        }
                        else
                        {
                            item = new AIScoredTarget
                            {
                                Target = tacAITarget,
                                Score = 1f
                            };
                        }
                        targets.Add(item);
                    }

                    if (includeSelf)
                    {
                        bool selfOk = true;
                        if (coverOnly)
                        {
                            if (selfCoverState == 0)
                                selfCoverState = FastHasCoversAround(tacActor, tacActor.Pos) ? (byte)2 : (byte)1;
                            else
                                _moveZoneCoverHits++;
                            selfOk = selfCoverState == 2;
                        }
                        if (selfOk)
                        {
                            TacAITarget tacAITarget2 = new TacAITarget
                            {
                                Pos = tacActor.Pos,
                                PathLength = 0f,
                                MoveAbility = moveAbility
                            };
                            AIScoredTarget item2;
                            if (prevScoredTarget != null)
                            {
                                tacAITarget2.MergeWith(prevScoredTarget.Target);
                                item2 = new AIScoredTarget
                                {
                                    Target = tacAITarget2,
                                    Score = prevScoredTarget.Score
                                };
                            }
                            else
                            {
                                item2 = new AIScoredTarget
                                {
                                    Target = tacAITarget2,
                                    Score = 1f
                                };
                            }
                            targets.Add(item2);
                        }
                    }
                }
            }
            finally
            {
                ReturnMoveTargetList(materialized);
            }
        }

        // =====================================================================
        // #5 AISafePathConsideration.Evaluate + IsVisibleAlongPath
        // =====================================================================
        private static readonly AccessTools.FieldRef<AISafePathConsideration, HashSet<TacticalActor>> _safePathSeenRef =
            CreateFieldRef<AISafePathConsideration, HashSet<TacticalActor>>("_enemiesThatCanSeeTheTarget");
        private static readonly List<TacticalActor> _safePathEnemiesScratch = new List<TacticalActor>(32);

        internal static bool SafePathEvaluatePrefix(
            AISafePathConsideration __instance,
            IAIActor actor,
            IAITarget target,
            ref float __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiBoost) || _safePathSeenRef == null)
                return true;

            TacticalActor tacticalActor = (TacticalActor)actor;
            TacAITarget tacAITarget = (TacAITarget)target;
            TacticalPathRequest aiPathRequest = tacticalActor.TacticalLevel.GetAiPathRequest(tacticalActor, tacticalActor.AIActor.MaxPathLength);
            aiPathRequest.Src = tacticalActor.Pos;
            aiPathRequest.Dst = tacAITarget.Pos;
            aiPathRequest.Calculate();
            if (aiPathRequest.Status != PathStatus.Complete)
            {
                __result = 0f;
                return false;
            }

            AISafePathConsiderationDef def = __instance.Def;
            ActorType enemyMask = tacticalActor.AIActor.GetEnemyMask(def.EnemyMask);
            _safePathEnemiesScratch.Clear();
            try
            {
                foreach (TacticalActorBase e in tacticalActor.TacticalFaction.AIBlackboard.GetEnemies(enemyMask))
                {
                    TacticalActor ta = e as TacticalActor;
                    if (ta != null)
                        _safePathEnemiesScratch.Add(ta);
                }

                HashSet<TacticalActor> seen = _safePathSeenRef(__instance);
                if (FastIsVisibleAlongPath(aiPathRequest, tacticalActor, _safePathEnemiesScratch, seen))
                {
                    int clamped = seen.Count.ClampHigh(def.MaxEnemies);
                    float score = 1f - (float)clamped / (float)def.MaxEnemies;
                    if (score < 0.0001f)
                    {
                        __result = score;
                        return false;
                    }
                    if (def.CheckOverwatch)
                    {
                        float owDmg = 0f;
                        foreach (TacticalActor item in seen)
                        {
                            if (item.Status.GetStatus<OverwatchStatus>() != null)
                            {
                                Weapon selectedWeapon = item.Equipments.SelectedWeapon;
                                if (selectedWeapon != null)
                                    owDmg += selectedWeapon.GetMaxDamage(tacticalActor, AttackType.Overwatch);
                            }
                        }
                        if (owDmg > 0f)
                        {
                            float health = tacticalActor.Health.Value;
                            float clampedDmg = owDmg.ClampHigh(health);
                            score *= 1f - clampedDmg / health;
                        }
                    }
                    __result = score;
                    return false;
                }

                __result = 1f;
                return false;
            }
            finally
            {
                _safePathEnemiesScratch.Clear();
            }
        }

        internal static bool SafePathIsVisibleAlongPathPrefix(
            PathRequest pathRequest,
            TacticalActor targetActor,
            List<TacticalActor> enemies,
            HashSet<TacticalActor> enemiesThatCanSeeTheTarget,
            ref bool __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiBoost))
                return true;

            __result = FastIsVisibleAlongPath(pathRequest, targetActor, enemies, enemiesThatCanSeeTheTarget);
            return false;
        }

        private static bool FastIsVisibleAlongPath(
            PathRequest pathRequest,
            TacticalActor targetActor,
            List<TacticalActor> enemies,
            HashSet<TacticalActor> enemiesThatCanSeeTheTarget)
        {
            _safePathRuns++;
            enemiesThatCanSeeTheTarget.Clear();
            int enemyCount = enemies.Count;
            if (enemyCount == 0)
                return false;

            List<PathNode> path = pathRequest.Path;
            int pathCount = path.Count;
            if (pathCount == 0)
                return false;

            bool coverScope = EnterSyncCoverScope(targetActor != null ? targetActor.Map : null);
            try
            {
                float pathLength = path[pathCount - 1].CumulativeDistance;
                for (float distance = 0f; distance < pathLength; distance += 1f)
                {
                    Vector3 pt = pathRequest.PointAtDistance(distance);
                    if (CheckEnemiesAtPoint(enemies, enemyCount, targetActor, pt, enemiesThatCanSeeTheTarget))
                        return true;
                }

                Vector3 lastPt = path[pathCount - 1].Position;
                if (CheckEnemiesAtPoint(enemies, enemyCount, targetActor, lastPt, enemiesThatCanSeeTheTarget))
                    return true;

                return enemiesThatCanSeeTheTarget.Count > 0;
            }
            finally
            {
                if (coverScope)
                    ExitSyncCoverScope();
            }
        }

        private static bool CheckEnemiesAtPoint(
            List<TacticalActor> enemies,
            int enemyCount,
            TacticalActor targetActor,
            Vector3 point,
            HashSet<TacticalActor> enemiesThatCanSeeTheTarget)
        {
            for (int i = 0; i < enemyCount; i++)
            {
                TacticalActor enemy = enemies[i];
                if (enemiesThatCanSeeTheTarget.Contains(enemy))
                {
                    _safePathEnemySkipped++;
                    continue;
                }
                if (TacticalFactionVision.CheckVisibleLineBetweenActors(enemy, enemy.Pos, targetActor, false, point))
                {
                    enemiesThatCanSeeTheTarget.Add(enemy);
                    if (enemiesThatCanSeeTheTarget.Count == enemyCount)
                        return true;
                }
            }
            return false;
        }

        // =====================================================================
        // #6 DestructableBase.GetCollidersBounds + SupportStruct.Tick
        // =====================================================================
        private struct SupportNodeInfo
        {
            public DestructableBase Db;
            public bool HasDb;
            public Bounds Bounds;
            public bool HasBounds;
            public bool CanSupport;
            public bool HasCanSupport;
        }

        private static readonly List<Collider> _colliderScratch = new List<Collider>(32);
        private static bool _inCollidersBounds;

        private static bool _supportInitDone;
        private static bool _supportReady;
        private static AccessTools.FieldRef<List<Bounds>> _supDamagedRef;
        private static AccessTools.FieldRef<List<Transform>> _supTestedRef;
        private static AccessTools.FieldRef<List<Transform>> _supUnvisitedRef;
        private static AccessTools.FieldRef<HashSet<Transform>> _supMarkedRef;
        private static AccessTools.FieldRef<int> _supNumStepsRef;
        private static readonly AccessTools.FieldRef<BaseMap, List<ActorComponent>> _baseMapActorsRef =
            CreateFieldRef<BaseMap, List<ActorComponent>>("_actors");

        private static Collider[] _supportOverlapBuf = new Collider[256];
        private static readonly HashSet<Transform> _supportTransformSet = new HashSet<Transform>();
        private static readonly List<TacticalActorBase> _supportActorsScratch = new List<TacticalActorBase>(64);
        private static readonly List<Collider> _supportNonDbColliders = new List<Collider>(32);
        private static readonly Dictionary<Transform, SupportNodeInfo> _supportNodeCache = new Dictionary<Transform, SupportNodeInfo>(256);
        private static bool _inSupportTick;

        internal static bool InitSupportStructBridge()
        {
            if (_supportInitDone)
                return _supportReady;
            _supportInitDone = true;

            Type t = typeof(SupportStruct);
            _supDamagedRef = CreateStaticFieldRef<List<Bounds>>(t, "_damaged");
            _supTestedRef = CreateStaticFieldRef<List<Transform>>(t, "_testedForSupport");
            _supUnvisitedRef = CreateStaticFieldRef<List<Transform>>(t, "_unvisited");
            _supMarkedRef = CreateStaticFieldRef<HashSet<Transform>>(t, "_marked");
            _supNumStepsRef = CreateStaticFieldRef<int>(t, "_numQuerySteps");

            _supportReady = _supDamagedRef != null
                && _supTestedRef != null
                && _supUnvisitedRef != null
                && _supMarkedRef != null
                && _supNumStepsRef != null;
            return _supportReady;
        }

        internal static bool DestructableGetCollidersBoundsPrefix(
            DestructableBase __instance,
            ref Bounds bounds,
            ref bool __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiBoost) || _inCollidersBounds)
                return true;

            _inCollidersBounds = true;
            try
            {
                _colliderScratch.Clear();
                __instance.GetComponentsInChildren<Collider>(false, _colliderScratch);
                int excludeLayer = UnityLayers.SeeThroughPass.Index;
                bool found = false;
                Bounds acc = default(Bounds);
                int count = _colliderScratch.Count;
                for (int i = 0; i < count; i++)
                {
                    Collider c = _colliderScratch[i];
                    if (c.gameObject.layer != excludeLayer)
                    {
                        if (!found)
                        {
                            acc = c.bounds;
                            found = true;
                        }
                        else
                        {
                            acc.Encapsulate(c.bounds);
                        }
                    }
                }
                bounds = acc;
                __result = found;
                _colliderBoundsHits++;
                return false;
            }
            finally
            {
                _colliderScratch.Clear();
                _inCollidersBounds = false;
            }
        }

        private static int OverlapBoxAutoGrow(Vector3 center, Vector3 extents)
        {
            while (true)
            {
                int count = Physics.OverlapBoxNonAlloc(center, extents, _supportOverlapBuf, Quaternion.identity, UnityLayers.BlockingAll, QueryTriggerInteraction.Ignore);
                if (count < _supportOverlapBuf.Length)
                    return count;
                _supportOverlapBuf = new Collider[_supportOverlapBuf.Length * 2];
            }
        }

        private static SupportNodeInfo GetSupportNodeInfo(Transform t)
        {
            if (!_supportNodeCache.TryGetValue(t, out SupportNodeInfo info))
            {
                info.Db = t.GetComponent<DestructableBase>();
                info.HasDb = true;
                _supportNodeCache[t] = info;
            }
            else
            {
                _supportBoundsHits++;
            }
            return info;
        }

        private static Bounds GetSupportBounds(Transform t)
        {
            SupportNodeInfo info = GetSupportNodeInfo(t);
            if (!info.HasBounds)
            {
                if ((bool)info.Db)
                {
                    info.Bounds = info.Db.GetBounds();
                }
                else
                {
                    _supportNonDbColliders.Clear();
                    t.GetComponentsInChildren<Collider>(false, _supportNonDbColliders);
                    int count = _supportNonDbColliders.Count;
                    if (count > 0)
                    {
                        Bounds acc = _supportNonDbColliders[0].bounds;
                        for (int i = 1; i < count; i++)
                            acc.Encapsulate(_supportNonDbColliders[i].bounds);
                        info.Bounds = acc;
                    }
                    else
                    {
                        info.Bounds = default(Bounds);
                    }
                    _supportNonDbColliders.Clear();
                }
                info.HasBounds = true;
                _supportNodeCache[t] = info;
            }
            return info.Bounds;
        }

        private static bool SupportCanSupportNeighbours(Transform t)
        {
            SupportNodeInfo info = GetSupportNodeInfo(t);
            if (!info.HasCanSupport)
            {
                info.CanSupport = !(bool)info.Db || info.Db.CanSupportNeighbours();
                info.HasCanSupport = true;
                _supportNodeCache[t] = info;
            }
            return info.CanSupport;
        }

        private static bool SupportIsGrounded(Transform t)
        {
            SupportNodeInfo info = GetSupportNodeInfo(t);
            if (!(bool)info.Db)
                return true;
            // DestructableBase.IsGrounded() is non-virtual: return GetBounds().min.y < 0.15f.
            return GetSupportBounds(t).min.y < 0.15f;
        }

        private static bool SupportIsInRange(Bounds neighbourBounds, Bounds testedBounds)
        {
            Vector3 d = neighbourBounds.center - testedBounds.center;
            d.y = 0f;
            return d.sqrMagnitude < 16.81f;
        }

        private static void SupportResetQuery(List<Transform> tested, List<Transform> unvisited, HashSet<Transform> marked)
        {
            marked.Clear();
            unvisited.Clear();
            tested.RemoveAt(0);
            _supNumStepsRef() = 0;
        }

        internal static bool SupportStructTickPrefix()
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiBoost) || !_supportReady || _inSupportTick)
                return true;
            if (SupportStruct.SkipQueries)
                return false;

            List<Bounds> damaged = _supDamagedRef();
            List<Transform> tested = _supTestedRef();
            if (damaged.Count == 0 && tested.Count == 0)
                return false;

            List<Transform> unvisited = _supUnvisitedRef();
            HashSet<Transform> marked = _supMarkedRef();

            _inSupportTick = true;
            _supportTicks++;
            try
            {
                // UpdateDamagedList(16) — exact same batch size & reverse iteration order.
                if (damaged.Count > 0)
                {
                    int minIdx = Mathf.Max(0, damaged.Count - 16);
                    for (int i = damaged.Count - 1; i >= minIdx; i--)
                    {
                        Bounds b = damaged[i];
                        b.min -= Vector3.one * 0.2f;
                        b.max += Vector3.one * 0.2f;
                        int hitCount = OverlapBoxAutoGrow(b.center, b.extents);
                        _supportTransformSet.Clear();
                        for (int c = 0; c < hitCount; c++)
                        {
                            if (DestructableBase.GetFromCollider(_supportOverlapBuf[c], out DestructableBase db))
                                _supportTransformSet.Add(db.transform);
                        }
                        if (_supportTransformSet.Count > 0)
                        {
                            foreach (Transform tr in _supportTransformSet)
                            {
                                if (!tested.Contains(tr))
                                    tested.Add(tr);
                            }
                            _supportTransformSet.Clear();
                        }
                        damaged.RemoveAt(i);
                    }

                    TacticalMap map = GameUtl.CurrentLevel().GetComponent<TacticalLevelController>().Map;
                    _supportActorsScratch.Clear();
                    if (_baseMapActorsRef != null)
                    {
                        List<ActorComponent> allActors = _baseMapActorsRef(map);
                        int allCount = allActors.Count;
                        for (int a = 0; a < allCount; a++)
                        {
                            TacticalActorBase tab = allActors[a] as TacticalActorBase;
                            if (tab != null)
                                _supportActorsScratch.Add(tab);
                        }
                    }
                    else
                    {
                        foreach (TacticalActorBase tab in map.GetActors<TacticalActorBase>())
                            _supportActorsScratch.Add(tab);
                    }
                    for (int a = _supportActorsScratch.Count - 1; a >= 0; a--)
                    {
                        _supportActorsScratch[a].OnSupportStructChanged();
                    }
                    _supportActorsScratch.Clear();
                }

                // UpdateCurrentSupportQuery(1000) — exact same 1000-step budget.
                for (int step = 0; step < 1000; step++)
                {
                    if (tested.Count == 0)
                        break;

                    Transform root;
                    while (true)
                    {
                        root = tested[0];
                        if (root.gameObject.activeInHierarchy && !SupportIsGrounded(root))
                            break;
                        SupportResetQuery(tested, unvisited, marked);
                        if (tested.Count == 0)
                        {
                            root = null;
                            break;
                        }
                    }
                    if (root == null)
                        break;

                    if (unvisited.Count == 0)
                    {
                        marked.Add(root);
                        unvisited.Add(root);
                    }

                    Bounds rootBounds = GetSupportBounds(root);
                    Transform current = unvisited[0];
                    bool groundedFound = false;
                    if (current.gameObject.activeInHierarchy)
                    {
                        Bounds curBounds = GetSupportBounds(current);
                        int hitCount = OverlapBoxAutoGrow(curBounds.center, curBounds.extents);
                        _supportTransformSet.Clear();
                        for (int c = 0; c < hitCount; c++)
                        {
                            if (MapObstructions.GetValidRenderer(_supportOverlapBuf[c], out Renderer r))
                                _supportTransformSet.Add(r.transform);
                        }
                        foreach (Transform neighbour in _supportTransformSet)
                        {
                            if (!marked.Contains(neighbour) && SupportIsInRange(GetSupportBounds(neighbour), rootBounds) && SupportCanSupportNeighbours(neighbour))
                            {
                                if (SupportIsGrounded(neighbour))
                                {
                                    SupportResetQuery(tested, unvisited, marked);
                                    groundedFound = true;
                                    break;
                                }
                                marked.Add(neighbour);
                                unvisited.Add(neighbour);
                            }
                        }
                        _supportTransformSet.Clear();
                    }

                    if (!groundedFound)
                    {
                        unvisited.RemoveAt(0);
                        if (unvisited.Count == 0)
                        {
                            try
                            {
                                Breakable breakable = root.GetComponent<Breakable>();
                                if ((bool)breakable)
                                {
                                    breakable.ApplyDamage(rootBounds.center, 0.5f, 100f);
                                }
                                else
                                {
                                    Destructable destructable = root.GetComponent<Destructable>();
                                    if ((bool)destructable)
                                        destructable.FullDestroy();
                                }
                            }
                            finally
                            {
                                // Destruction mutates colliders/bounds/active flags: invalidate per-Tick bounds cache immediately.
                                _supportNodeCache.Clear();
                            }
                            SupportResetQuery(tested, unvisited, marked);
                        }
                    }

                    _supNumStepsRef()++;
                }

                return false;
            }
            finally
            {
                _supportTransformSet.Clear();
                _supportActorsScratch.Clear();
                _supportNonDbColliders.Clear();
                _supportNodeCache.Clear();
                _inSupportTick = false;
            }
        }

        // =====================================================================
        // #7 Batch 1 (BitAiTurbo): AISafePositionConsideration 4-bit cover mask
        // =====================================================================
        private static int TryGetOrthoDirBit(Vector3 dir)
        {
            if (dir.y == 0f)
            {
                if (dir.z == 0f)
                {
                    if (dir.x == 1f) return 1 << 0;
                    if (dir.x == -1f) return 1 << 1;
                }
                else if (dir.x == 0f)
                {
                    if (dir.z == 1f) return 1 << 2;
                    if (dir.z == -1f) return 1 << 3;
                }
            }
            return 0;
        }

        private static float SafePosGetCoverProtection(AISafePositionConsiderationDef def, CoverType coverType)
        {
            switch (coverType)
            {
                case CoverType.None: return def.NoneCoverProtection;
                case CoverType.Low: return def.LowCoverProtection;
                case CoverType.High: return def.HighCoverProtection;
                default: throw new ArgumentException("Can't get cover protection for invalid CoverType");
            }
        }

        private static void PopulateFallbackCoverSet(HashSet<Vector3> set, int mask)
        {
            if ((mask & (1 << 0)) != 0) set.Add(Vector3.right);
            if ((mask & (1 << 1)) != 0) set.Add(Vector3.left);
            if ((mask & (1 << 2)) != 0) set.Add(Vector3.forward);
            if ((mask & (1 << 3)) != 0) set.Add(Vector3.back);
        }

        internal static bool SafePositionEvaluatePrefix(
            AISafePositionConsideration __instance,
            IAIActor actor,
            IAITarget target,
            ref float __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiTurbo))
                return true;

            _safePosRuns++;
            TacticalActor tacticalActor = (TacticalActor)actor;
            TacAITarget tacAITarget = (TacAITarget)target;
            TacticalVoxelMatrix voxelMatrix = tacticalActor.TacticalLevel.VoxelMatrix;
            if (!tacticalActor.IsImmuneTo(voxelMatrix.VoxelMatrixData.FireDamageTypeDef))
            {
                TacticalVoxel voxel = voxelMatrix.GetVoxel(tacAITarget.Pos);
                if (voxel == null)
                {
                    if (voxelMatrix.IsPositionInBounds(tacAITarget.Pos))
                    {
                        Debug.LogError($"[ERROR] Voxel at position {tacAITarget.Pos} is null. This should not happen.");
                    }
                }
                else if (voxel.GetVoxelType() == TacticalVoxelType.Fire)
                {
                    __result = 0f;
                    return false;
                }
            }

            AISafePositionConsiderationDef def = __instance.Def;
            int coverMask = 0;
            HashSet<Vector3> fallbackDirs = null;
            float num = 0f;
            float num2 = 0f;
            int num3 = 0;
            int num4 = 0;
            float num5 = def.VisionRange * def.VisionRange;
            Vector3 targetPos = tacAITarget.Pos;
            TacticalPerception perception = tacticalActor.TacticalPerception;
            TacticalMap map = tacticalActor.Map;
            float actorHeight = perception.Height;

            IEnumerable<TacticalActorBase> enemies = tacticalActor.TacticalFaction.AIBlackboard.GetEnemies(tacticalActor.AIActor.GetEnemyMask(def.EnemyMask));
            bool coverScope = EnterSyncCoverScope(map);
            try
            {
                foreach (TacticalActorBase enemy in enemies)
                {
                    ProcessSafePosEnemy(
                        enemy, tacticalActor, targetPos, num5, perception, map, actorHeight, def,
                        ref num, ref num2, ref num3, ref num4, ref coverMask, ref fallbackDirs);
                }
            }
            finally
            {
                if (coverScope)
                    ExitSyncCoverScope();
            }

            float num6 = 1f;
            if (num2 > 0f)
                num6 = num / num2;

            float num7 = 1f;
            if (num3 > 0)
                num7 = (num3 == num4) ? def.VisionScoreWhenVisibleByAllEnemies : (1f - (float)num4 / (float)num3);

            if (fallbackDirs != null && fallbackDirs.Count > TacticalMap.OrthogonalGridDirections.Count)
            {
                string text = "";
                foreach (Vector3 item in fallbackDirs)
                    text = string.Concat(text, item, " ");
                Debug.LogError($"!!! More than {TacticalMap.OrthogonalGridDirections.Count} cover directions calculated by {def.name}, while evaluating ai actions of {tacticalActor}: " + text, tacticalActor);
            }

            __result = num6 * num7;
            return false;
        }

        private static void ProcessSafePosEnemy(
            TacticalActorBase enemy,
            TacticalActor tacticalActor,
            Vector3 targetPos,
            float visionRangeSq,
            TacticalPerception perception,
            TacticalMap map,
            float actorHeight,
            AISafePositionConsiderationDef def,
            ref float num,
            ref float num2,
            ref int num3,
            ref int num4,
            ref int coverMask,
            ref HashSet<Vector3> fallbackDirs)
        {
            num3++;
            Vector3 enemyPos = enemy.Pos;
            if (!((targetPos - enemyPos).sqrMagnitude < visionRangeSq)
                || !TacticalFactionVision.CheckVisibleLineBetweenActors(enemy, enemyPos, tacticalActor, true, targetPos))
            {
                return;
            }
            num4++;
            Vector3 vector = enemyPos - targetPos;
            if (Utl.Equals(vector.x, 0f) && Utl.Equals(vector.z, 0f))
            {
                Debug.LogWarning($"Enemy {enemy.name} is in direction {vector} - above/below me {tacticalActor.name}. This enemy is ignored.", tacticalActor);
                return;
            }
            Vector3 coverDirection = perception.GetCoverDirection(targetPos, vector);
            if (fallbackDirs == null)
            {
                int bit = TryGetOrthoDirBit(coverDirection);
                if (bit != 0)
                {
                    if ((coverMask & bit) == 0)
                    {
                        CoverInfo coverInfo = map.GetCoverInfoInDirection(targetPos, coverDirection, actorHeight);
                        coverMask |= bit;
                        num += SafePosGetCoverProtection(def, coverInfo.CoverType);
                        num2 += def.HighCoverProtection;
                    }
                    return;
                }
                fallbackDirs = new HashSet<Vector3>(Vector3EqualityComparer.Default);
                PopulateFallbackCoverSet(fallbackDirs, coverMask);
            }

            if (!fallbackDirs.Contains(coverDirection))
            {
                CoverInfo coverInfo = map.GetCoverInfoInDirection(targetPos, coverDirection, actorHeight);
                fallbackDirs.Add(coverDirection);
                num += SafePosGetCoverProtection(def, coverInfo.CoverType);
                num2 += def.HighCoverProtection;
            }
        }

        // =====================================================================
        // #8 Batch 1 (BitAiTurbo): AIUtil.GetShootTargetsWithScores scratch
        // =====================================================================
        private static readonly List<List<TacticalAbilityTarget>> _shootTargetScratchPool = new List<List<TacticalAbilityTarget>>(4);
        private static readonly Comparison<KeyValuePair<TacticalAbilityTarget, float>> _shootScoreDescComparer = CompareShootTargetScoreDesc;

        private static int CompareShootTargetScoreDesc(KeyValuePair<TacticalAbilityTarget, float> a, KeyValuePair<TacticalAbilityTarget, float> b)
        {
            return b.Value.CompareTo(a.Value);
        }

        private static List<TacticalAbilityTarget> RentShootTargetScratch()
        {
            int last = _shootTargetScratchPool.Count - 1;
            if (last >= 0)
            {
                List<TacticalAbilityTarget> list = _shootTargetScratchPool[last];
                _shootTargetScratchPool.RemoveAt(last);
                return list;
            }
            return new List<TacticalAbilityTarget>(16);
        }

        private static void ReturnShootTargetScratch(List<TacticalAbilityTarget> list)
        {
            list.Clear();
            if (_shootTargetScratchPool.Count < 4)
                _shootTargetScratchPool.Add(list);
        }

        internal static bool GetShootTargetsWithScoresPrefix(
            Weapon weapon,
            TacticalAbilityTarget target,
            Vector3 shooterPosition,
            ref List<KeyValuePair<TacticalAbilityTarget, float>> __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiTurbo))
                return true;

            _shootScoresRuns++;
            List<TacticalAbilityTarget> scratch = RentShootTargetScratch();
            try
            {
                // Fully drain GetShootTargets first so TargetDummyActivationLock is released before scoring.
                foreach (TacticalAbilityTarget t in weapon.GetShootTargets(target, shooterPosition))
                    scratch.Add(t);

                int count = scratch.Count;
                List<KeyValuePair<TacticalAbilityTarget, float>> results = new List<KeyValuePair<TacticalAbilityTarget, float>>(count);
                DamagePayload payload = weapon.GetDamagePayload();
                for (int i = 0; i < count; i++)
                {
                    TacticalAbilityTarget item = scratch[i];
                    DamageResult damageResult = default(DamageResult);
                    IDamageReceiver receiver = (IDamageReceiver)item.TacticalItem ?? item.Actor;
                    payload.CalculateDamageResultForAiTarget(item.Actor, receiver, ref damageResult);
                    float score = damageResult.HealthDamage + damageResult.ArmorDamage;
                    results.Add(new KeyValuePair<TacticalAbilityTarget, float>(item, score));
                }
                results.Sort(_shootScoreDescComparer);
                __result = results;
                return false;
            }
            finally
            {
                ReturnShootTargetScratch(scratch);
            }
        }

        // =====================================================================
        // #9 Batch 1 (BitAiTurbo): AIAbilityDisabledStateConsideration cached filter
        // =====================================================================
        private sealed class DisabledFilterCacheEntry
        {
            public string[] Snapshot;
            public IgnoredAbilityDisabledStatesFilter Filter;
        }

        private static ConditionalWeakTable<AIAbilityDisabledStateConsiderationDef, DisabledFilterCacheEntry> _disabledFilterCache =
            new ConditionalWeakTable<AIAbilityDisabledStateConsiderationDef, DisabledFilterCacheEntry>();
        private static readonly ConditionalWeakTable<AIAbilityDisabledStateConsiderationDef, DisabledFilterCacheEntry>.CreateValueCallback _createDisabledFilterEntry =
            CreateDisabledFilterEntry;

        private static DisabledFilterCacheEntry CreateDisabledFilterEntry(AIAbilityDisabledStateConsiderationDef key) => new DisabledFilterCacheEntry();

        private static bool IgnoredStatesMatch(string[] current, string[] snapshot)
        {
            if (snapshot == null || current.Length != snapshot.Length)
                return false;
            for (int i = 0; i < current.Length; i++)
            {
                if (!string.Equals(current[i], snapshot[i], StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        internal static bool DisabledStateEvaluatePrefix(
            AIAbilityDisabledStateConsideration __instance,
            IAIActor actor,
            IAITarget target,
            ref float __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiTurbo))
                return true;

            AIAbilityDisabledStateConsiderationDef def = __instance.Def;
            TacticalActorBase actor2 = (TacticalActorBase)actor;
            TacAITarget target2 = target as TacAITarget;
            TacticalAbility ability = def.GetAbility(actor2, target2);
            if (ability == null)
            {
                __result = 0f;
                return false;
            }

            string[] ignored = def.IgnoredStates;
            if (ignored == null)
                return true;

            DisabledFilterCacheEntry entry = _disabledFilterCache.GetValue(def, _createDisabledFilterEntry);
            IgnoredAbilityDisabledStatesFilter filter;
            if (entry.Filter != null && IgnoredStatesMatch(ignored, entry.Snapshot))
            {
                filter = entry.Filter;
                _disabledFilterHits++;
            }
            else
            {
                int len = ignored.Length;
                string[] snap = new string[len];
                AbilityDisabledState[] states = new AbilityDisabledState[len];
                for (int i = 0; i < len; i++)
                {
                    snap[i] = ignored[i];
                    states[i] = new AbilityDisabledState(ignored[i]);
                }
                filter = new IgnoredAbilityDisabledStatesFilter(states);
                entry.Snapshot = snap;
                entry.Filter = filter;
                _disabledFilterRebuilds++;
            }

            __result = (ability.GetDisabledState(filter).Key == def.AbilityDisabledState) ? 1f : 0f;
            return false;
        }

        // =====================================================================
        // #10 Batch 1 (BitAiTurbo): MoveAbility.CacheTargetsDataInRangeAsync (no throwaway ToList)
        // =====================================================================
        private static bool _moveAsyncInitDone;
        private static bool _moveAsyncReady;
        private static Func<MoveAbility, TacticalPathRequest, Vector3, float, IEnumerable<MoveAbilityTargetData>> _moveGetTargetsInRange;

        internal static bool InitMoveAsyncBridge()
        {
            if (_moveAsyncInitDone)
                return _moveAsyncReady;
            _moveAsyncInitDone = true;

            MethodInfo mi = AccessTools.Method(
                typeof(MoveAbility),
                "GetTargetsDataInRange",
                new[] { typeof(TacticalPathRequest), typeof(Vector3), typeof(float) });
            if (mi != null)
            {
                try
                {
                    _moveGetTargetsInRange = (Func<MoveAbility, TacticalPathRequest, Vector3, float, IEnumerable<MoveAbilityTargetData>>)Delegate.CreateDelegate(
                        typeof(Func<MoveAbility, TacticalPathRequest, Vector3, float, IEnumerable<MoveAbilityTargetData>>), mi);
                }
                catch (Exception)
                {
                    _moveGetTargetsInRange = null;
                }
            }
            _moveAsyncReady = _moveGetTargetsInRange != null;
            return _moveAsyncReady;
        }

        internal static bool MoveCacheTargetsAsyncPrefix(
            MoveAbility __instance,
            TacticalPathRequest pathRequest,
            float range,
            ref IEnumerator<NextUpdate> __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiTurbo) || !_moveAsyncReady)
                return true;

            _moveAsyncRuns++;
            __result = FastCacheTargetsDataInRangeAsync(__instance, pathRequest, range);
            return false;
        }

        internal static void MoveCacheTargetsAsyncPostfix(ref IEnumerator<NextUpdate> __result)
        {
            if (__result != null && Volatile.Read(ref _activeAiTurnDepth) > 0)
                __result = new TimedPrecalcEnumerator(__result);
        }

        private static IEnumerator<NextUpdate> FastCacheTargetsDataInRangeAsync(
            MoveAbility ability,
            TacticalPathRequest pathRequest,
            float range)
        {
            TacticalActor tacActor = ability.TacticalActor;
            TacticalAbility[] ignoredAbilities = new TacticalAbility[]
            {
                tacActor.GetAbility<PanicAbility>(),
                tacActor.GetAbility<AIEvaluationAbility>()
            };
            if (tacActor.HasExecutingAbility(ignoredAbilities))
            {
                Debug.LogError(ability.GetType().Name + ".CacheTargetsDataInRangeAsync() shouldn't be called while " + tacActor.name + " is executing abilities. This will invalidate the situation cache at wrong time.");
            }

            Vector3 actorPos = tacActor.Pos;
            Func<MoveAbility, TacticalPathRequest, Vector3, float, IEnumerable<MoveAbilityTargetData>> getTargets = _moveGetTargetsInRange;
            Action taskAction = delegate
            {
                // Drain sequence completely so MoveAbilityTargets' CachedEnumerable populates without a throwaway ToList().
                using (IEnumerator<MoveAbilityTargetData> en = getTargets(ability, pathRequest, actorPos, range).GetEnumerator())
                {
                    while (en.MoveNext()) { }
                }
            };
            ExecuteOnMainThread component = GameUtl.Game().GetComponent<ExecuteOnMainThread>();
            yield return ability.Timing.Call(component.RunAsTask(taskAction));
        }

        // =====================================================================
        // #11 Batch 1 (BitAiTurbo): Sync-scoped cover cache + precomputed 6-AABB fast path
        // =====================================================================
        [StructLayout(LayoutKind.Explicit)]
        private struct FloatIntUnion
        {
            [FieldOffset(0)] public float F;
            [FieldOffset(0)] public int I;
        }

        private static int FloatToRawIntBits(float value)
        {
            FloatIntUnion u = default(FloatIntUnion);
            u.F = value;
            return u.I;
        }

        private struct CoverCacheKey : IEquatable<CoverCacheKey>
        {
            public readonly int Gx;
            public readonly int Gy;
            public readonly int Gz;
            public readonly int Dx;
            public readonly int Dz;

            public CoverCacheKey(Vector3 groundPos, Vector3 dir)
            {
                Gx = FloatToRawIntBits(groundPos.x);
                Gy = FloatToRawIntBits(groundPos.y);
                Gz = FloatToRawIntBits(groundPos.z);
                Dx = FloatToRawIntBits(dir.x);
                Dz = FloatToRawIntBits(dir.z);
            }

            public bool Equals(CoverCacheKey other)
            {
                return Gx == other.Gx && Gy == other.Gy && Gz == other.Gz && Dx == other.Dx && Dz == other.Dz;
            }

            public override bool Equals(object obj)
            {
                return obj is CoverCacheKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = Gx;
                    h = (h * 397) ^ Gy;
                    h = (h * 397) ^ Gz;
                    h = (h * 397) ^ Dx;
                    h = (h * 397) ^ Dz;
                    return h;
                }
            }
        }

        private sealed class CoverCacheKeyComparer : IEqualityComparer<CoverCacheKey>
        {
            public bool Equals(CoverCacheKey x, CoverCacheKey y) => x.Equals(y);
            public int GetHashCode(CoverCacheKey obj) => obj.GetHashCode();
        }

        private static readonly CoverCacheKeyComparer _coverKeyComparer = new CoverCacheKeyComparer();
        private static readonly Dictionary<CoverCacheKey, byte> _syncCoverEntries = new Dictionary<CoverCacheKey, byte>(256, _coverKeyComparer);
        private static TacticalMap _syncCoverScopeMap;
        private static int _syncCoverScopeDepth;
        private static int _syncCoverScopeEpoch;
        private static int _coverEpoch;
        private static int _mainThreadId = Thread.CurrentThread.ManagedThreadId;
        private static readonly Collider[] _coverClipsBuf = new Collider[16];
        private static readonly Vector3[] _coverBoxCenters = new Vector3[6];
        private static readonly Vector3[] _coverBoxExtents = new Vector3[6];
        private static bool _coverBoxesInitialized;
        private static int _coverThicknessBits;
        private static int _coverProtrudeBits;

        // Strictly synchronous, mutation-free cover cache scope: cleared on every scope exit and any epoch bump.
        private static bool EnterSyncCoverScope(TacticalMap map)
        {
            if (map == null || !PerfFixes.IsOn(PerfFixes.BitAiTurbo) || Thread.CurrentThread.ManagedThreadId != _mainThreadId)
                return false;

            if (_syncCoverScopeDepth == 0)
            {
                _syncCoverEntries.Clear();
                _syncCoverScopeMap = map;
                _syncCoverScopeEpoch = Volatile.Read(ref _coverEpoch);
            }
            _syncCoverScopeDepth++;
            return true;
        }

        private static void ExitSyncCoverScope()
        {
            _syncCoverScopeDepth--;
            if (_syncCoverScopeDepth <= 0)
            {
                _syncCoverScopeDepth = 0;
                _syncCoverEntries.Clear();
                _syncCoverScopeMap = null;
            }
        }

        internal static void BumpCoverEpoch()
        {
            Interlocked.Increment(ref _coverEpoch);
            Interlocked.Increment(ref _coverInvalidations);
        }

        internal static void OnCoverMapLifecycle()
        {
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            Interlocked.Increment(ref _coverEpoch);
            Interlocked.Increment(ref _coverInvalidations);
            _syncCoverEntries.Clear();
            _syncCoverScopeMap = null;
            _syncCoverScopeDepth = 0;
            _activeOverwatches.Clear();
            _overwatchSynced = false;
        }

        private static void EnsureCoverBoxes()
        {
            float thickness = TacticalMap.AABBThickness;
            float protrude = TacticalMap.AABBProtrude;
            int tBits = FloatToRawIntBits(thickness);
            int pBits = FloatToRawIntBits(protrude);
            if (_coverBoxesInitialized && tBits == _coverThicknessBits && pBits == _coverProtrudeBits)
                return;

            float y = 1.2f / 2f - thickness / 2f;
            float y2 = 1.2f - thickness / 2f;
            Vector3 size = new Vector3(protrude * 2f, thickness, thickness);
            Bounds b0 = new Bounds(new Vector3(0.5f, y, thickness / 2f - 0.5f), size);
            Bounds b1 = new Bounds(new Vector3(0.5f, y, 0f), size);
            Bounds b2 = new Bounds(new Vector3(0.5f, y, (0f - thickness) / 2f + 0.5f), size);
            Bounds b3 = new Bounds(new Vector3(0.5f, y2, thickness / 2f - 0.5f), size);
            Bounds b4 = new Bounds(new Vector3(0.5f, y2, 0f), size);
            Bounds b5 = new Bounds(new Vector3(0.5f, y2, (0f - thickness) / 2f + 0.5f), size);
            _coverBoxCenters[0] = b0.center; _coverBoxExtents[0] = b0.extents;
            _coverBoxCenters[1] = b1.center; _coverBoxExtents[1] = b1.extents;
            _coverBoxCenters[2] = b2.center; _coverBoxExtents[2] = b2.extents;
            _coverBoxCenters[3] = b3.center; _coverBoxExtents[3] = b3.extents;
            _coverBoxCenters[4] = b4.center; _coverBoxExtents[4] = b4.extents;
            _coverBoxCenters[5] = b5.center; _coverBoxExtents[5] = b5.extents;
            _coverThicknessBits = tBits;
            _coverProtrudeBits = pBits;
            _coverBoxesInitialized = true;
            Interlocked.Increment(ref _coverEpoch);
        }

        private static bool FastClipsWithCover(Vector3 center, Vector3 extents)
        {
            int count = Physics.OverlapBoxNonAlloc(center, extents, _coverClipsBuf, Quaternion.identity, UnityLayers.BlockingAll, QueryTriggerInteraction.Ignore);
            bool hit = false;
            for (int i = 0; i < count; i++)
            {
                Collider c = _coverClipsBuf[i];
                _coverClipsBuf[i] = null;
                // Live validity & tag/parent/SlidingDoor checks every call (no cross-frame instance-ID cache).
                if (hit || c == null || !c.enabled || !c.gameObject.activeInHierarchy)
                    continue;
                Transform parent = c.transform.parent;
                bool isIgnored = c.CompareTag("WindowPane")
                    || c.GetComponent<SlidingDoor>() != null
                    || (parent != null && parent.GetComponent<SlidingDoor>() != null);
                if (!isIgnored)
                    hit = true;
            }
            return hit;
        }

        internal static bool GetCoverInfoInDirectionPrefix(
            TacticalMap __instance,
            Vector3 groundPos,
            Vector3 dir,
            float actorHeight,
            ref CoverInfo __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiTurbo) || !TacticalMap.UseAABBCoverDetection)
                return true;
            if (Thread.CurrentThread.ManagedThreadId != _mainThreadId)
                return true;

            dir.y = 0f;
            if (dir.x.IsZero() && dir.z.IsZero())
            {
                __result = CoverInfo.NoCover;
                return false;
            }
            dir.Normalize();

            EnsureCoverBoxes();

            bool useCache = _syncCoverScopeDepth > 0 && ReferenceEquals(__instance, _syncCoverScopeMap);
            CoverCacheKey key = default(CoverCacheKey);
            if (useCache)
            {
                int epoch = Volatile.Read(ref _coverEpoch);
                if (epoch != _syncCoverScopeEpoch)
                {
                    _syncCoverEntries.Clear();
                    _syncCoverScopeEpoch = epoch;
                }

                key = new CoverCacheKey(groundPos, dir);
                if (_syncCoverEntries.TryGetValue(key, out byte cached))
                {
                    _coverHits++;
                    if (cached == (byte)CoverType.None)
                    {
                        __result = new CoverInfo
                        {
                            CoverType = CoverType.None,
                            DirectionFromSource = dir
                        };
                    }
                    else
                    {
                        __result = new CoverInfo
                        {
                            Hit = new RaycastHit
                            {
                                point = groundPos + new Vector3(0f, 0.3f, 0f),
                                normal = Vector3.up
                            },
                            CoverType = (CoverType)cached,
                            DirectionFromSource = dir
                        };
                    }
                    return false;
                }
            }

            _coverMisses++;
            CoverType computed = CoverType.High;
            for (int i = 0; i < 3; i++)
            {
                Vector3 bc = _coverBoxCenters[i];
                Vector3 be = _coverBoxExtents[i];
                Vector3 oc = new Vector3(
                    groundPos.x + (bc.x * dir.x - bc.z * dir.z),
                    groundPos.y + bc.y,
                    groundPos.z + (bc.x * dir.z + bc.z * dir.x));
                Vector3 oe = new Vector3(
                    Mathf.Abs(be.x * dir.x - be.z * dir.z),
                    be.y,
                    Mathf.Abs(be.x * dir.z + be.z * dir.x));
                if (!FastClipsWithCover(oc, oe))
                {
                    computed = CoverType.None;
                    break;
                }
            }

            if (computed != CoverType.None)
            {
                for (int j = 3; j < 6; j++)
                {
                    Vector3 bc = _coverBoxCenters[j];
                    Vector3 be = _coverBoxExtents[j];
                    Vector3 oc = new Vector3(
                        groundPos.x + (bc.x * dir.x - bc.z * dir.z),
                        groundPos.y + bc.y,
                        groundPos.z + (bc.x * dir.z + bc.z * dir.x));
                    Vector3 oe = new Vector3(
                        Mathf.Abs(be.x * dir.x - be.z * dir.z),
                        be.y,
                        Mathf.Abs(be.x * dir.z + be.z * dir.x));
                    if (!FastClipsWithCover(oc, oe))
                    {
                        computed = CoverType.Low;
                        break;
                    }
                }
            }

            if (useCache && Volatile.Read(ref _coverEpoch) == _syncCoverScopeEpoch)
            {
                if (_syncCoverEntries.Count >= 4096)
                    _syncCoverEntries.Clear();
                _syncCoverEntries[key] = (byte)computed;
            }

            if (computed == CoverType.None)
            {
                __result = new CoverInfo
                {
                    CoverType = CoverType.None,
                    DirectionFromSource = dir
                };
            }
            else
            {
                __result = new CoverInfo
                {
                    Hit = new RaycastHit
                    {
                        point = groundPos + new Vector3(0f, 0.3f, 0f),
                        normal = Vector3.up
                    },
                    CoverType = computed,
                    DirectionFromSource = dir
                };
            }
            return false;
        }

        // =====================================================================
        // #12 Batch 1 (BitAiTurbo): TriggerOverwatch Priority.Low zero-overwatch fast exit
        // =====================================================================
        private static readonly HashSet<OverwatchStatus> _activeOverwatches = new HashSet<OverwatchStatus>();
        private static bool _overwatchSynced;

        internal static void OnOverwatchApplied(OverwatchStatus status)
        {
            if (status != null && status.Applied)
                _activeOverwatches.Add(status);
        }

        internal static void OnOverwatchUnapplied(OverwatchStatus status)
        {
            if (status != null)
                _activeOverwatches.Remove(status);
        }

        private static void CollectActorOverwatches(TacticalActor ta)
        {
            StatusComponent sc = ta != null ? ta.Status : null;
            if (sc == null)
                return;
            List<Status> statuses = sc.Statuses;
            int sCount = statuses.Count;
            for (int j = 0; j < sCount; j++)
            {
                if (statuses[j] is OverwatchStatus ow)
                    _activeOverwatches.Add(ow);
            }
        }

        internal static bool TriggerOverwatchPrefix(TacticalLevelController __instance, TacticalActor target)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiTurbo))
                return true;
            if (__instance.OverwatchTarget != null)
                return false;

            if (!_overwatchSynced)
            {
                _activeOverwatches.Clear();
                TacticalMap map = __instance.Map;
                if (map != null)
                {
                    if (_baseMapActorsRef != null)
                    {
                        List<ActorComponent> actors = _baseMapActorsRef(map);
                        int count = actors.Count;
                        for (int i = 0; i < count; i++)
                            CollectActorOverwatches(actors[i] as TacticalActor);
                    }
                    else
                    {
                        foreach (TacticalActor ta in map.GetActors<TacticalActor>())
                            CollectActorOverwatches(ta);
                    }
                }
                _overwatchSynced = true;
            }

            if (_activeOverwatches.Count == 0)
            {
                _owFastSkip++;
                return false;
            }
            return true;
        }

        // =====================================================================
        // #13 Batch 1 (BitAiTurbo): NodePath zero-alloc A* ([ThreadStatic] pooled scratch)
        // =====================================================================
        private struct FastNodeScore
        {
            public GraphNode Node;
            public float Score;
        }

        private sealed class FastNodeScoreComparer : IComparer<FastNodeScore>
        {
            public int Compare(FastNodeScore a, FastNodeScore b) => a.Score.CompareTo(b.Score);
        }

        private static readonly FastNodeScoreComparer _fastNodeScoreComparer = new FastNodeScoreComparer();
        [ThreadStatic] private static List<MinHeap<FastNodeScore>> _npFrontierPool;
        [ThreadStatic] private static List<Dictionary<GraphNode, Pathfinder<GraphNode>.NodeInfo>> _npVisitedPool;

        private static MinHeap<FastNodeScore> RentFastFrontier()
        {
            List<MinHeap<FastNodeScore>> pool = _npFrontierPool;
            if (pool != null && pool.Count > 0)
            {
                int last = pool.Count - 1;
                MinHeap<FastNodeScore> heap = pool[last];
                pool.RemoveAt(last);
                return heap;
            }
            return new MinHeap<FastNodeScore>(64, _fastNodeScoreComparer);
        }

        private static void ReturnFastFrontier(MinHeap<FastNodeScore> heap)
        {
            heap.Clear();
            List<MinHeap<FastNodeScore>> pool = _npFrontierPool;
            if (pool == null)
            {
                pool = new List<MinHeap<FastNodeScore>>(4);
                _npFrontierPool = pool;
            }
            if (pool.Count < 4)
                pool.Add(heap);
        }

        private static Dictionary<GraphNode, Pathfinder<GraphNode>.NodeInfo> RentFastVisited()
        {
            List<Dictionary<GraphNode, Pathfinder<GraphNode>.NodeInfo>> pool = _npVisitedPool;
            if (pool != null && pool.Count > 0)
            {
                int last = pool.Count - 1;
                Dictionary<GraphNode, Pathfinder<GraphNode>.NodeInfo> dict = pool[last];
                pool.RemoveAt(last);
                return dict;
            }
            return new Dictionary<GraphNode, Pathfinder<GraphNode>.NodeInfo>(256);
        }

        private static void ReturnFastVisited(Dictionary<GraphNode, Pathfinder<GraphNode>.NodeInfo> dict)
        {
            dict.Clear();
            List<Dictionary<GraphNode, Pathfinder<GraphNode>.NodeInfo>> pool = _npVisitedPool;
            if (pool == null)
            {
                pool = new List<Dictionary<GraphNode, Pathfinder<GraphNode>.NodeInfo>>(4);
                _npVisitedPool = pool;
            }
            if (pool.Count < 4)
                pool.Add(dict);
        }

        private static float ComputeFastEdgeCost(
            GraphNode from,
            GraphNode neighbour,
            List<GraphNode.LinkTarget> links,
            int linkCount,
            NodeAreas areas,
            NavAreas navAreas,
            INavCostFactorFuncs costFactorFuncs)
        {
            // Exact match to GraphNode.GetMinimumDistanceLinkIndex (order + !(d >= nodeDist) NaN semantics).
            float baseLen = (neighbour.Center - from.Center).magnitude;
            float nodeDist = float.PositiveInfinity;
            for (int j = 0; j < linkCount; j++)
            {
                GraphNode.LinkTarget other = links[j];
                if (ReferenceEquals(other.Node, neighbour) && areas.Intersects(other.Link.Areas))
                {
                    float d = baseLen * other.Link.CostFactor;
                    if (!(d >= nodeDist))
                        nodeDist = d;
                }
            }

            if (float.IsPositiveInfinity(nodeDist))
                return nodeDist;

            float factor = costFactorFuncs.CostFactorFunc(from.Center, neighbour.Center, navAreas);
            float total = nodeDist * factor;
            if (total < 0f || float.IsNaN(total) || float.IsInfinity(total))
            {
                Debug.LogError($"The cost between nodes {from} and {neighbour} is illegal: {total}. Clamping it to 1");
                total = 1f;
            }
            return total;
        }

        private static void FastUpdateQuery(
            Pathfinder<GraphNode>.NodeInfo currentNodeInfo,
            GraphNode neighbour,
            MinHeap<FastNodeScore> frontier,
            Dictionary<GraphNode, Pathfinder<GraphNode>.NodeInfo> visited,
            float distanceToStart,
            float heuristicDistance)
        {
            bool existed = true;
            if (!visited.TryGetValue(neighbour, out Pathfinder<GraphNode>.NodeInfo info))
            {
                info = new Pathfinder<GraphNode>.NodeInfo
                {
                    Node = neighbour,
                    DistanceToStart = float.MaxValue
                };
                existed = false;
            }
            if (distanceToStart < info.DistanceToStart)
            {
                info.Node = neighbour;
                info.CameFromNodeInfo = currentNodeInfo;
                info.DistanceToStart = distanceToStart;
            }
            if (!existed)
            {
                visited[neighbour] = info;
                frontier.Push(new FastNodeScore
                {
                    Node = neighbour,
                    Score = info.DistanceToStart + heuristicDistance
                });
            }
        }

        private static bool BacktraceFromVisited(
            GraphNode startNode,
            GraphNode endNode,
            List<Pathfinder<GraphNode>.PathElement> outPath,
            Dictionary<GraphNode, Pathfinder<GraphNode>.NodeInfo> visited,
            NodeAreas areas,
            NodeObstacle obstacle)
        {
            outPath.Clear();
            if (!visited.TryGetValue(endNode, out Pathfinder<GraphNode>.NodeInfo value))
                return false;

            int num = 0;
            while (true)
            {
                outPath.Add(new Pathfinder<GraphNode>.PathElement
                {
                    Node = value.Node,
                    CumulativeDistance = value.DistanceToStart
                });
                num++;
                if (num > 4096)
                {
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine("\n\r=========================================================================");
                    sb.AppendLine($"{num} iterations for a path backtrace is impossible in this game.");
                    sb.AppendLine("StartNode.Pos=" + startNode + " | CurrentNode.Pos=" + value.Node + " | EndNode.Pos=" + endNode);
                    if (startNode != null && value.Node != null)
                    {
                        sb.AppendLine($"StartNode.Graph.Version={startNode.Graph.Version} | CurrentNode.Graph.Version={value.Node.Graph.Version}");
                        sb.AppendLine($"StartNode.Graph.Equals(CurrentNode.Graph) => {startNode.Graph.Equals(value.Node.Graph)}");
                        sb.AppendLine($"StartNode.Graph.HashCode={startNode.GetHashCode()} | CurrentNode.Graph.HashCode={value.Node.GetHashCode()}");
                    }
                    sb.AppendLine("=========================================================================");
                    throw new InvalidOperationException(sb.ToString());
                }
                if (value.Node.Equals(startNode))
                    break;
                value = value.CameFromNodeInfo;
                if (value == null)
                {
                    outPath.Clear();
                    return false;
                }
            }
            outPath.Reverse();
            outPath[0] = new Pathfinder<GraphNode>.PathElement
            {
                Node = outPath[0].Node,
                CumulativeDistance = 0f
            };
            for (int i = 1; i < outPath.Count; i++)
            {
                float cumulativeDistance = outPath[i - 1].CumulativeDistance
                    + outPath[i - 1].Node.GetDistance(outPath[i].Node, areas, GraphNode.AreasType.Effective, obstacle);
                outPath[i] = new Pathfinder<GraphNode>.PathElement
                {
                    Node = outPath[i].Node,
                    CumulativeDistance = cumulativeDistance
                };
            }
            return true;
        }

        internal static bool NodePathFindAStarPathPrefix(
            NodePath __instance,
            GraphNode target,
            List<GraphNode> goals,
            List<Pathfinder<GraphNode>.PathElement> outPath,
            ref bool __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitAiTurbo))
                return true;

            NodePathSourceData src = __instance.SourceData;
            if (src == null || src.Origin == null || outPath == null)
                return true;

            outPath.Clear();
            if (target == null || goals == null || goals.Count == 0)
            {
                __result = false;
                return false;
            }

            GraphNode origin = src.Origin;
            Vector3 targetCenter = target.Center;
            NodeAreas areas = src.Areas;
            NavAreas navAreas = new NavAreas(areas.AreaMask);
            NodeObstacle obstacle = src.ObstacleToIgnore;
            float maxDistance = src.MaxDistance;
            INavCostFactorFuncs costFactorFuncs = src.NavCostFactorFuncs;

            MinHeap<FastNodeScore> frontier = RentFastFrontier();
            Dictionary<GraphNode, Pathfinder<GraphNode>.NodeInfo> localVisited = RentFastVisited();
            try
            {
                frontier.Push(new FastNodeScore { Node = origin, Score = (targetCenter - origin.Center).magnitude });
                localVisited[origin] = new Pathfinder<GraphNode>.NodeInfo { Node = origin };

                GraphNode found = null;
                if (localVisited.ContainsKey(target))
                {
                    found = target;
                }
                else
                {
                    int goalCount = goals.Count;
                    for (int i = 0; i < goalCount; i++)
                    {
                        if (localVisited.ContainsKey(goals[i]))
                        {
                            found = goals[i];
                            break;
                        }
                    }
                }

                if (found == null)
                {
                    while (frontier.Count > 0)
                    {
                        GraphNode node = frontier.Pop().Node;
                        Pathfinder<GraphNode>.NodeInfo nodeInfo = localVisited[node];
                        List<GraphNode.LinkTarget> links = node.Links;
                        int linkCount = links.Count;
                        for (int i = 0; i < linkCount; i++)
                        {
                            GraphNode.LinkTarget lt = links[i];
                            if (!areas.Intersects(lt.Link.Areas))
                                continue;
                            GraphNode neighbour = lt.Node;
                            if (!areas.Intersects(neighbour.GetAreas(GraphNode.AreasType.Effective, obstacle)))
                                continue;

                            float newDist = nodeInfo.DistanceToStart + ComputeFastEdgeCost(
                                node, neighbour, links, linkCount, areas, navAreas, costFactorFuncs);
                            if (newDist <= maxDistance)
                            {
                                float heuristic = (targetCenter - neighbour.Center).magnitude;
                                FastUpdateQuery(nodeInfo, neighbour, frontier, localVisited, newDist, heuristic);
                            }
                        }

                        if (goals.Contains(node))
                        {
                            found = node;
                            break;
                        }
                    }
                }

                Interlocked.Increment(ref _npAStarRuns);
                __result = (found != null) && BacktraceFromVisited(origin, found, outPath, localVisited, areas, obstacle);
                return false;
            }
            finally
            {
                ReturnFastFrontier(frontier);
                ReturnFastVisited(localVisited);
            }
        }

        // =====================================================================
        // #14 Batch 1 (BitAiTurbo): aiTime=thinkMs/precalcMs/otherMs/turnMs telemetry
        // =====================================================================
        private sealed class TimedAiTurnEnumerator : IEnumerator<NextUpdate>
        {
            private readonly IEnumerator<NextUpdate> _inner;
            private readonly System.Diagnostics.Stopwatch _sw;
            private bool _started;
            private bool _finished;

            public TimedAiTurnEnumerator(IEnumerator<NextUpdate> inner)
            {
                _inner = inner;
                _sw = new System.Diagnostics.Stopwatch();
            }

            public NextUpdate Current => _inner.Current;
            object IEnumerator.Current => _inner.Current;

            public bool MoveNext()
            {
                if (!_started)
                {
                    _started = true;
                    Interlocked.Increment(ref _activeAiTurnDepth);
                    _sw.Start();
                }
                bool hasMore;
                try
                {
                    hasMore = _inner.MoveNext();
                }
                catch
                {
                    Finish();
                    throw;
                }
                if (!hasMore)
                    Finish();
                return hasMore;
            }

            public void Reset() => _inner.Reset();

            public void Dispose()
            {
                try
                {
                    _inner.Dispose();
                }
                finally
                {
                    Finish();
                }
            }

            private void Finish()
            {
                if (!_finished)
                {
                    _finished = true;
                    if (_started)
                    {
                        _sw.Stop();
                        Interlocked.Decrement(ref _activeAiTurnDepth);
                        Interlocked.Add(ref _aiTurnMs, _sw.ElapsedMilliseconds);
                    }
                }
            }
        }

        private sealed class TimedPrecalcEnumerator : IEnumerator<NextUpdate>
        {
            private readonly IEnumerator<NextUpdate> _inner;
            private readonly System.Diagnostics.Stopwatch _sw;
            private bool _started;
            private bool _finished;

            public TimedPrecalcEnumerator(IEnumerator<NextUpdate> inner)
            {
                _inner = inner;
                _sw = new System.Diagnostics.Stopwatch();
            }

            public NextUpdate Current => _inner.Current;
            object IEnumerator.Current => _inner.Current;

            public bool MoveNext()
            {
                if (!_started)
                {
                    _started = true;
                    _sw.Start();
                }
                bool hasMore;
                try
                {
                    hasMore = _inner.MoveNext();
                }
                catch
                {
                    Finish();
                    throw;
                }
                if (!hasMore)
                    Finish();
                return hasMore;
            }

            public void Reset() => _inner.Reset();

            public void Dispose()
            {
                try
                {
                    _inner.Dispose();
                }
                finally
                {
                    Finish();
                }
            }

            private void Finish()
            {
                if (!_finished)
                {
                    _finished = true;
                    if (_started)
                    {
                        _sw.Stop();
                        long ms = _sw.ElapsedMilliseconds;
                        Interlocked.Add(ref _aiPrecalcWaitMs, ms);
                        Interlocked.Add(ref _aiEvalPrecalcMs, ms);
                    }
                }
            }
        }

        private static bool IsMp2ClientHoldEnumerator(IEnumerator<NextUpdate> enumerator)
        {
            if (enumerator == null)
                return false;
            string fullName = enumerator.GetType().FullName;
            return fullName != null
                && (fullName.IndexOf("HoldUntilHostHandsOn", StringComparison.Ordinal) >= 0
                    || fullName.IndexOf("ClientAiGate", StringComparison.Ordinal) >= 0);
        }

        internal static void AiFactionTimeStartPostfix()
        {
            if (Volatile.Read(ref _activeAiTurnDepth) > 0)
                Interlocked.Exchange(ref _aiEvalPrecalcMs, 0L);
        }

        internal static void AiFactionTimeStopPostfix(AIFaction __instance)
        {
            if (__instance == null || Volatile.Read(ref _activeAiTurnDepth) <= 0)
                return;

            long totalEvalMs = __instance.TotalTimeElapsedMS;
            long precalcMs = Interlocked.Exchange(ref _aiEvalPrecalcMs, 0L);
            long thinkMs = totalEvalMs > precalcMs ? (totalEvalMs - precalcMs) : 0L;
            Interlocked.Add(ref _aiThinkMs, thinkMs);
        }

        internal static void TacticalFactionAiUpdateCrtPostfix(ref IEnumerator<NextUpdate> __result)
        {
            if (__result != null && !IsMp2ClientHoldEnumerator(__result))
                __result = new TimedAiTurnEnumerator(__result);
        }
    }

    // =========================================================================
    // Harmony patch entries (auto-discovered via PatchAll; each gracefully no-ops)
    // =========================================================================

    [HarmonyPatch(
        typeof(TacticalFactionVision),
        nameof(TacticalFactionVision.CheckVisibleLine),
        new[] { typeof(TacticalActorBase), typeof(Vector3), typeof(Vector3), typeof(float), typeof(float), typeof(bool), typeof(PhysicsCast) })]
    internal static class PerfAiBoost_TacticalFactionVision_CheckVisibleLine_Patch
    {
        static bool Prepare() => AccessTools.Method(
            typeof(TacticalFactionVision),
            nameof(TacticalFactionVision.CheckVisibleLine),
            new[] { typeof(TacticalActorBase), typeof(Vector3), typeof(Vector3), typeof(float), typeof(float), typeof(bool), typeof(PhysicsCast) }) != null;

        static bool Prefix(
            TacticalActorBase fromActor,
            Vector3 fromActorPos,
            Vector3 dst,
            float basePerceptionRange,
            float rangeMultiplier,
            bool peek,
            ref bool __result) =>
            PerfAiBoost.CheckVisibleLinePrefix(fromActor, fromActorPos, dst, basePerceptionRange, rangeMultiplier, peek, ref __result);
    }

    [HarmonyPatch(
        typeof(TacticalFactionVision),
        nameof(TacticalFactionVision.CheckVisibleLineBetweenActors),
        new[] { typeof(TacticalActorBase), typeof(Vector3), typeof(TacticalActorBase), typeof(bool), typeof(float), typeof(Vector3?), typeof(float), typeof(PhysicsCast) })]
    internal static class PerfAiBoost_TacticalFactionVision_CheckVisibleLineBetweenActors_Patch
    {
        static bool Prepare() => AccessTools.Method(
            typeof(TacticalFactionVision),
            nameof(TacticalFactionVision.CheckVisibleLineBetweenActors),
            new[] { typeof(TacticalActorBase), typeof(Vector3), typeof(TacticalActorBase), typeof(bool), typeof(float), typeof(Vector3?), typeof(float), typeof(PhysicsCast) }) != null;

        static bool Prefix(
            TacticalActorBase fromActor,
            Vector3 fromActorPos,
            TacticalActorBase toActor,
            bool checkAllPoints,
            float basePerceptionRange,
            Vector3? otherPos,
            float rangeMultiplier,
            PhysicsCast visibilityCast,
            ref bool __result) =>
            PerfAiBoost.CheckVisibleLineBetweenActors8Prefix(
                fromActor, fromActorPos, toActor, checkAllPoints, basePerceptionRange, otherPos, rangeMultiplier, visibilityCast, ref __result);
    }

    [HarmonyPatch(typeof(TiledNav), nameof(TiledNav.CalculatePath), new[] { typeof(NavMeshPathRequest) })]
    internal static class PerfAiBoost_TiledNav_CalculatePath_Patch
    {
        static bool Prepare() => PerfAiBoost.InitTiledNavBridge();
        static bool Prefix(TiledNav __instance, NavMeshPathRequest request) => PerfAiBoost.TiledNavCalculatePathPrefix(__instance, request);
    }

    [HarmonyPatch(typeof(GraphNode), nameof(GraphNode.RemoveLinkTarget), new[] { typeof(NodeLink), typeof(GraphNode) })]
    internal static class PerfAiBoost_GraphNode_RemoveLinkTarget_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(GraphNode), nameof(GraphNode.RemoveLinkTarget), new[] { typeof(NodeLink), typeof(GraphNode) }) != null;
        static bool Prefix(GraphNode __instance, NodeLink link, GraphNode node) => PerfAiBoost.GraphNodeRemoveLinkTargetPrefix(__instance, link, node);
    }

    [HarmonyPatch(
        typeof(AIFaction),
        nameof(AIFaction.EvaluateTargets),
        new[] { typeof(AIAction), typeof(IAIActor), typeof(object), typeof(IList<AIScoredTarget>), typeof(AIFaction.TargetEvaluatedHandler) })]
    internal static class PerfAiBoost_AIFaction_EvaluateTargets_Patch
    {
        static bool Prepare() => PerfAiBoost.InitAiEvalBridge();

        // Low priority so mod Prefixes (e.g. TFTVAISquadTasks) run first.
        [HarmonyPriority(Priority.Low)]
        static bool Prefix(
            AIFaction __instance,
            AIAction action,
            IAIActor actor,
            object context,
            IList<AIScoredTarget> actionTargets,
            AIFaction.TargetEvaluatedHandler onTargetEvaluated,
            ref IEnumerator<NextUpdate> __result) =>
            PerfAiBoost.AiFactionEvaluateTargetsPrefix(__instance, action, actor, context, actionTargets, onTargetEvaluated, ref __result);
    }

    [HarmonyPatch(typeof(AIActorMovementZoneTargetGenerator), nameof(AIActorMovementZoneTargetGenerator.FillTargets))]
    internal static class PerfAiBoost_AIActorMovementZoneTargetGenerator_FillTargets_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(AIActorMovementZoneTargetGenerator), nameof(AIActorMovementZoneTargetGenerator.FillTargets)) != null;

        static bool Prefix(
            AIActorMovementZoneTargetGenerator __instance,
            AIFaction faction,
            IAIActor actor,
            object context,
            AITargetGenerator prevGen,
            IList<AIScoredTarget> prevGenTargets,
            IList<AIScoredTarget> targets,
            ref IEnumerator<NextUpdate> __result) =>
            PerfAiBoost.MoveZoneFillTargetsPrefix(__instance, faction, actor, context, prevGen, prevGenTargets, targets, ref __result);
    }

    [HarmonyPatch(typeof(AISafePathConsideration), nameof(AISafePathConsideration.Evaluate), new[] { typeof(IAIActor), typeof(IAITarget), typeof(object) })]
    internal static class PerfAiBoost_AISafePathConsideration_Evaluate_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(AISafePathConsideration), nameof(AISafePathConsideration.Evaluate), new[] { typeof(IAIActor), typeof(IAITarget), typeof(object) }) != null;

        static bool Prefix(AISafePathConsideration __instance, IAIActor actor, IAITarget target, ref float __result) =>
            PerfAiBoost.SafePathEvaluatePrefix(__instance, actor, target, ref __result);
    }

    [HarmonyPatch(
        typeof(AISafePathConsideration),
        "IsVisibleAlongPath",
        new[] { typeof(PathRequest), typeof(TacticalActor), typeof(List<TacticalActor>), typeof(HashSet<TacticalActor>) })]
    internal static class PerfAiBoost_AISafePathConsideration_IsVisibleAlongPath_Patch
    {
        static bool Prepare() => AccessTools.Method(
            typeof(AISafePathConsideration),
            "IsVisibleAlongPath",
            new[] { typeof(PathRequest), typeof(TacticalActor), typeof(List<TacticalActor>), typeof(HashSet<TacticalActor>) }) != null;

        static bool Prefix(
            PathRequest pathRequest,
            TacticalActor targetActor,
            List<TacticalActor> enemies,
            HashSet<TacticalActor> enemiesThatCanSeeTheTarget,
            ref bool __result) =>
            PerfAiBoost.SafePathIsVisibleAlongPathPrefix(pathRequest, targetActor, enemies, enemiesThatCanSeeTheTarget, ref __result);
    }

    [HarmonyPatch(
        typeof(DestructableBase),
        "GetCollidersBounds",
        new[] { typeof(Bounds) },
        new[] { ArgumentType.Out })]
    internal static class PerfAiBoost_DestructableBase_GetCollidersBounds_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(DestructableBase), "GetCollidersBounds", new[] { typeof(Bounds).MakeByRefType() }) != null;

        static bool Prefix(DestructableBase __instance, ref Bounds bounds, ref bool __result) =>
            PerfAiBoost.DestructableGetCollidersBoundsPrefix(__instance, ref bounds, ref __result);
    }

    [HarmonyPatch(typeof(SupportStruct), nameof(SupportStruct.Tick))]
    internal static class PerfAiBoost_SupportStruct_Tick_Patch
    {
        static bool Prepare() => PerfAiBoost.InitSupportStructBridge();
        static bool Prefix() => PerfAiBoost.SupportStructTickPrefix();
    }

    // -------------------------------------------------------------------------
    // Batch 1 (BitAiTurbo) Harmony patch entries
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(AISafePositionConsideration), nameof(AISafePositionConsideration.Evaluate), new[] { typeof(IAIActor), typeof(IAITarget), typeof(object) })]
    internal static class PerfAiBoost_AISafePositionConsideration_Evaluate_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(AISafePositionConsideration), nameof(AISafePositionConsideration.Evaluate), new[] { typeof(IAIActor), typeof(IAITarget), typeof(object) }) != null;

        static bool Prefix(AISafePositionConsideration __instance, IAIActor actor, IAITarget target, ref float __result) =>
            PerfAiBoost.SafePositionEvaluatePrefix(__instance, actor, target, ref __result);
    }

    [HarmonyPatch(typeof(AIUtil), nameof(AIUtil.GetShootTargetsWithScores), new[] { typeof(Weapon), typeof(TacticalAbilityTarget), typeof(Vector3) })]
    internal static class PerfAiBoost_AIUtil_GetShootTargetsWithScores_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(AIUtil), nameof(AIUtil.GetShootTargetsWithScores), new[] { typeof(Weapon), typeof(TacticalAbilityTarget), typeof(Vector3) }) != null;

        // Low priority so mod Prefixes (e.g. TFTVAIShotMemo) run first.
        [HarmonyPriority(Priority.Low)]
        static bool Prefix(Weapon weapon, TacticalAbilityTarget target, Vector3 shooterPosition, ref List<KeyValuePair<TacticalAbilityTarget, float>> __result) =>
            PerfAiBoost.GetShootTargetsWithScoresPrefix(weapon, target, shooterPosition, ref __result);
    }

    [HarmonyPatch(typeof(AIAbilityDisabledStateConsideration), nameof(AIAbilityDisabledStateConsideration.Evaluate), new[] { typeof(IAIActor), typeof(IAITarget), typeof(object) })]
    internal static class PerfAiBoost_AIAbilityDisabledStateConsideration_Evaluate_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(AIAbilityDisabledStateConsideration), nameof(AIAbilityDisabledStateConsideration.Evaluate), new[] { typeof(IAIActor), typeof(IAITarget), typeof(object) }) != null;

        // Low priority so TFTV's heal Prefix (TFTVAIClassSkills) runs first.
        [HarmonyPriority(Priority.Low)]
        static bool Prefix(AIAbilityDisabledStateConsideration __instance, IAIActor actor, IAITarget target, ref float __result) =>
            PerfAiBoost.DisabledStateEvaluatePrefix(__instance, actor, target, ref __result);
    }

    [HarmonyPatch(typeof(MoveAbility), nameof(MoveAbility.CacheTargetsDataInRangeAsync), new[] { typeof(TacticalPathRequest), typeof(float) })]
    internal static class PerfAiBoost_MoveAbility_CacheTargetsDataInRangeAsync_Patch
    {
        static bool Prepare() => PerfAiBoost.InitMoveAsyncBridge();

        static bool Prefix(MoveAbility __instance, TacticalPathRequest pathRequest, float range, ref IEnumerator<NextUpdate> __result) =>
            PerfAiBoost.MoveCacheTargetsAsyncPrefix(__instance, pathRequest, range, ref __result);

        static void Postfix(ref IEnumerator<NextUpdate> __result) =>
            PerfAiBoost.MoveCacheTargetsAsyncPostfix(ref __result);
    }

    [HarmonyPatch(typeof(TacticalMap), nameof(TacticalMap.GetCoverInfoInDirection), new[] { typeof(Vector3), typeof(Vector3), typeof(float) })]
    internal static class PerfAiBoost_TacticalMap_GetCoverInfoInDirection_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(TacticalMap), nameof(TacticalMap.GetCoverInfoInDirection), new[] { typeof(Vector3), typeof(Vector3), typeof(float) }) != null;

        static bool Prefix(TacticalMap __instance, Vector3 groundPos, Vector3 dir, float actorHeight, ref CoverInfo __result) =>
            PerfAiBoost.GetCoverInfoInDirectionPrefix(__instance, groundPos, dir, actorHeight, ref __result);
    }

    [HarmonyPatch(typeof(TacticalMap), nameof(TacticalMap.RequestMapUpdate), new[] { typeof(TacticalMap.MapUpdateRequest) })]
    internal static class PerfAiBoost_TacticalMap_RequestMapUpdate_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(TacticalMap), nameof(TacticalMap.RequestMapUpdate), new[] { typeof(TacticalMap.MapUpdateRequest) }) != null;
        static void Postfix() => PerfAiBoost.BumpCoverEpoch();
    }

    [HarmonyPatch(typeof(TacticalMap), nameof(TacticalMap.InitMap))]
    internal static class PerfAiBoost_TacticalMap_InitMap_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(TacticalMap), nameof(TacticalMap.InitMap)) != null;
        static void Postfix() => PerfAiBoost.OnCoverMapLifecycle();
    }

    [HarmonyPatch(typeof(TacticalMap), nameof(TacticalMap.CleanupMap))]
    internal static class PerfAiBoost_TacticalMap_CleanupMap_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(TacticalMap), nameof(TacticalMap.CleanupMap)) != null;
        static void Postfix() => PerfAiBoost.OnCoverMapLifecycle();
    }

    [HarmonyPatch(typeof(TacticalNavLinkCreator), nameof(TacticalNavLinkCreator.UpdateNavLinks), new[] { typeof(Bounds) })]
    internal static class PerfAiBoost_TacticalNavLinkCreator_UpdateNavLinks_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(TacticalNavLinkCreator), nameof(TacticalNavLinkCreator.UpdateNavLinks), new[] { typeof(Bounds) }) != null;
        static void Postfix() => PerfAiBoost.BumpCoverEpoch();
    }

    [HarmonyPatch(typeof(SupportStruct), nameof(SupportStruct.RegisterDamaged), new[] { typeof(Bounds) })]
    internal static class PerfAiBoost_SupportStruct_RegisterDamaged_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(SupportStruct), nameof(SupportStruct.RegisterDamaged), new[] { typeof(Bounds) }) != null;
        static void Prefix() => PerfAiBoost.BumpCoverEpoch();
    }

    [HarmonyPatch(typeof(TacSituationCache), nameof(TacSituationCache.Invalidate))]
    internal static class PerfAiBoost_TacSituationCache_Invalidate_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(TacSituationCache), nameof(TacSituationCache.Invalidate)) != null;

        static void Postfix()
        {
            PerfAiBoost.BumpCoverEpoch();
        }
    }

    [HarmonyPatch(typeof(OverwatchStatus), nameof(OverwatchStatus.OnApply), new[] { typeof(StatusComponent) })]
    internal static class PerfAiBoost_OverwatchStatus_OnApply_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(OverwatchStatus), nameof(OverwatchStatus.OnApply), new[] { typeof(StatusComponent) }) != null;
        static void Postfix(OverwatchStatus __instance) => PerfAiBoost.OnOverwatchApplied(__instance);
    }

    [HarmonyPatch(typeof(OverwatchStatus), nameof(OverwatchStatus.OnUnapply))]
    internal static class PerfAiBoost_OverwatchStatus_OnUnapply_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(OverwatchStatus), nameof(OverwatchStatus.OnUnapply)) != null;
        static void Postfix(OverwatchStatus __instance) => PerfAiBoost.OnOverwatchUnapplied(__instance);
    }

    [HarmonyPatch(typeof(TacticalLevelController), nameof(TacticalLevelController.TriggerOverwatch), new[] { typeof(TacticalActor) })]
    internal static class PerfAiBoost_TacticalLevelController_TriggerOverwatch_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(TacticalLevelController), nameof(TacticalLevelController.TriggerOverwatch), new[] { typeof(TacticalActor) }) != null;

        // Low priority so TFTV DrillsHarmony MarkedWatch Prefix runs first.
        [HarmonyPriority(Priority.Low)]
        static bool Prefix(TacticalLevelController __instance, TacticalActor target) =>
            PerfAiBoost.TriggerOverwatchPrefix(__instance, target);
    }

    [HarmonyPatch(typeof(NodePath), nameof(NodePath.FindAStarPath), new[] { typeof(GraphNode), typeof(List<GraphNode>), typeof(List<Pathfinder<GraphNode>.PathElement>) })]
    internal static class PerfAiBoost_NodePath_FindAStarPath_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(NodePath), nameof(NodePath.FindAStarPath), new[] { typeof(GraphNode), typeof(List<GraphNode>), typeof(List<Pathfinder<GraphNode>.PathElement>) }) != null;
        static bool Prefix(NodePath __instance, GraphNode target, List<GraphNode> goals, List<Pathfinder<GraphNode>.PathElement> outPath, ref bool __result) =>
            PerfAiBoost.NodePathFindAStarPathPrefix(__instance, target, goals, outPath, ref __result);
    }

    [HarmonyPatch(typeof(AIFaction), nameof(AIFaction.TimeStart))]
    internal static class PerfAiBoost_AIFaction_TimeStart_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(AIFaction), nameof(AIFaction.TimeStart)) != null;
        static void Postfix() => PerfAiBoost.AiFactionTimeStartPostfix();
    }

    [HarmonyPatch(typeof(AIFaction), nameof(AIFaction.TimeStop))]
    internal static class PerfAiBoost_AIFaction_TimeStop_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(AIFaction), nameof(AIFaction.TimeStop)) != null;
        static void Postfix(AIFaction __instance) => PerfAiBoost.AiFactionTimeStopPostfix(__instance);
    }

    [HarmonyPatch(typeof(TacticalFaction), "AIUpdateCrt")]
    internal static class PerfAiBoost_TacticalFaction_AIUpdateCrt_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(TacticalFaction), "AIUpdateCrt") != null;
        static void Postfix(ref IEnumerator<NextUpdate> __result) => PerfAiBoost.TacticalFactionAiUpdateCrtPostfix(ref __result);
    }
}
